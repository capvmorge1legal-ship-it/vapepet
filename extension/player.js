(() => {
  const selectors = {
    title: '[data-test-id="TRACK_TITLE"],[class*="PlayerBarDesktopWithBackgroundProgressBar_trackTitle"],[class*="Meta_title"],.track__title',
    artist: '[data-test-id="TRACK_ARTISTS"],[class*="Meta_artists"],[class*="Meta_artist"],.track__artists',
    pause: 'button[aria-label*="пауз" i],button[aria-label="Pause" i],[data-test-id="PAUSE_BUTTON"],button:has(.d-icon_pause)',
    play: 'button[aria-label="Воспроизвести" i],button[aria-label="Играть" i],button[aria-label="Play" i],[data-test-id="PLAY_BUTTON"],button:has(.d-icon_play)',
    next: 'button[aria-label*="следующ" i],button[aria-label*="next" i],[data-test-id="NEXT_BUTTON"],button:has(.d-icon_track-next)',
    previous: 'button[aria-label*="предыдущ" i],button[aria-label*="previous" i],[data-test-id="PREVIOUS_BUTTON"],button:has(.d-icon_track-prev)'
  };
  function player() {
    const bars = [...document.querySelectorAll('[data-test-id="PLAYER_BAR"],[class*="FullscreenPlayer"][class*="_controls"],[class*="PlayerBar_root"],[class*="PlayerBarDesktopWithBackgroundProgressBar_root"],.player-controls')];
    return bars.find(bar => bar.getClientRects().length) || bars[0] || document;
  }
  const direction = {
    next: /(?:следующ|next(?:track|button|control)?)/i,
    previous: /(?:предыдущ|prev(?:ious)?(?:track|button|control)?)/i
  };
  function usable(button) {
    return !button.disabled && button.getAttribute("aria-disabled") !== "true" &&
      button.getClientRects().length > 0 && getComputedStyle(button).visibility === "visible";
  }
  function control(root, key) {
    const scope = root === document ? [document] : [root, document];
    for (const container of scope) {
      const exact = [...container.querySelectorAll(selectors[key])]
        .map(element => element.closest('button,[role="button"]'))
        .find(button => button && usable(button));
      if (exact) return exact;
      if (!direction[key]) continue;
      for (const button of container.querySelectorAll('button,[role="button"]')) {
        if (!usable(button)) continue;
        const attributes = ["aria-label", "title", "data-tooltip", "data-test-id", "data-testid"];
        const labels = attributes.map(name => button.getAttribute(name) || "");
        const ids = (button.getAttribute("aria-labelledby") || "").split(/\s+/);
        for (const id of ids) if (id) labels.push(document.getElementById(id)?.textContent || "");
        if (container !== document) {
          labels.push(button.className);
          for (const icon of button.querySelectorAll("svg, use")) {
            labels.push(icon.getAttribute("class"), icon.getAttribute("data-name"), icon.getAttribute("href"),
              icon.getAttribute("xlink:href"), icon.querySelector("title")?.textContent);
          }
        }
        if (labels.some(label => label && direction[key].test(label))) return button;
      }
    }
    return null;
  }

  let lastResult = null;
  function observed(result, state) {
    if (!result?.before) return false;
    if (result.action === "next" || result.action === "previous")
      return state.Title !== result.before.Title || state.Artist !== result.before.Artist;
    if (result.action === "toggle") return state.Playing !== result.before.Playing;
    if (result.action === "seek")
      return Math.abs(state.Position - result.target) < 1 && Math.abs(state.Position - result.before.Position) >= 0.25;
    return false;
  }
  async function execute(command, before, media) {
    if (command.Id) {
      const claim = await chrome.runtime.sendMessage({type: "vapepet-claim", command});
      if (!claim?.granted) return claim?.result || null;
    }
    const result = {id: command.Id, action: command.Action, status: "rejected", detail: "control unavailable"};
    try {
      const root = player();
      const playing = media ? !media.paused && !media.ended :
        navigator.mediaSession?.playbackState === "playing" || Boolean(control(root, "pause"));
      result.before = {Title: before.Title, Artist: before.Artist, Playing: playing,
        Position: media?.currentTime ?? before.Position};
      const action = command.Action;
      const button = action === "toggle" ? control(root, playing ? "pause" : "play") :
        (action === "next" || action === "previous") ? control(root, action) : null;
      if (command.ExpiresAtUnixMs && Date.now() >= command.ExpiresAtUnixMs) {
        result.status = "expired";
        result.detail = "delivery expired";
      } else if (button) {
        button.click();
        result.status = "clicked";
        result.detail = action + " button";
      } else if (action === "toggle" && media?.isConnected) {
        if (playing) media.pause(); else await media.play();
        result.status = "invoked";
        result.detail = "media element";
      } else if (action === "seek" && media?.isConnected && Number.isFinite(media.duration) &&
          Number.isFinite(command.Fraction)) {
        result.target = media.duration * Math.max(0, Math.min(1, command.Fraction));
        media.currentTime = result.target;
        result.status = "seeked";
        result.detail = "media element";
      }
    } catch {
      result.status = "unknown";
      result.detail = "player did not confirm the action";
    }
    if (!command.Id) return null;  // RC2 delivers a single response and accepts no acknowledgment.
    const finished = await chrome.runtime.sendMessage({type: "vapepet-finish", command, result});
    return finished?.result || null;
  }

  console.log("vapepet player: loaded", location.hostname);
  let busy = false;
  let missingTitle = false;
  async function update() {
    if (busy) return;
    busy = true;
    try {
      const root = player();
      const media = [...document.querySelectorAll("audio, video")].find(item => !item.paused && !item.ended) ||
        document.querySelector("audio");
      const session = navigator.mediaSession;
      const metadata = session?.metadata;
      const title = metadata?.title || root.querySelector(selectors.title)?.textContent?.trim();
      if (!title) {
        if (!missingTitle) console.log("vapepet player: track title unavailable", { mediaSession: Boolean(metadata), playerBar: root !== document });
        missingTitle = true;
        return;
      }
      missingTitle = false;
      const artist = metadata?.artist || root.querySelector(selectors.artist)?.textContent?.trim() || "";
      const cover = metadata?.artwork?.at(-1)?.src ||
        (root !== document ? root.querySelector("img")?.currentSrc : "") || "";
      const pausedButton = control(root, "pause");
      const playing = media ? !media.paused && !media.ended :
        session?.playbackState === "playing" || Boolean(pausedButton);
      const progress = root.querySelector('input[type="range"]:not([aria-label*="громк" i])');
      const state = {
        Title: title.slice(0, 400), Artist: artist.slice(0, 400), Cover: cover,
        Playing: playing, Position: media?.currentTime || Number(progress?.value) || 0,
        Duration: (Number.isFinite(media?.duration) ? media.duration : Number(progress?.max)) || 0
      };
      if (lastResult) {
        state.CommandId = lastResult.id;
        state.CommandStatus = lastResult.status;
        state.CommandDetail = lastResult.detail;
        state.CommandObserved = ["clicked", "invoked", "seeked"].includes(lastResult.status) && observed(lastResult, state);
        lastResult = null;
      }
      const command = await chrome.runtime.sendMessage({type: "vapepet-track", state});
      if (command?.Action) lastResult = await execute(command, state, media);
    } catch (error) { console.log("vapepet player:", error); } finally { busy = false; }
  }
  update();
  const timer = setInterval(() => {
    if (!chrome.runtime?.id) {
      clearInterval(timer);
      return;
    }
    update();
  }, 1000);
})();
