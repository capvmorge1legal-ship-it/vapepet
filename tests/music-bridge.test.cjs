const assert = require("node:assert/strict");
const {readFileSync} = require("node:fs");
const {join} = require("node:path");
const {test} = require("node:test");
const {runInNewContext} = require("node:vm");

const load = name => readFileSync(join(__dirname, "..", "extension", name), "utf8");
const workerSource = load("background.js");
const playerSource = load("player.js");
const url = "https://music.yandex.ru/";
const quiet = {log() {}};
const drain = () => new Promise(resolve => setImmediate(resolve));

function bridge(action, {missing = false, expired = false} = {}) {
  const command = {
    Id: "vp3-" + "0".repeat(32) + "-1",
    Tab: "test-client:4", Action: action, ExpiresAtUnixMs: Date.now() + (expired ? -1 : 10000)
  };
  const store = {bridgeKey: "0".repeat(64), bridgeClientId: "test-client"};
  const stats = {clicks: 0, acknowledgments: [], accepted: null, loseAck: false, loseReply: false,
    interceptFinish: false, rejectFinishStorage: false, rejectClaimStorage: false, coverPending: 0};
  let onMessage;
  let tabPoll;
  let documentNumber = 0;
  let title = "Before";
  let playing = true;
  const button = {
    getAttribute: () => null,
    getClientRects: () => [1],
    closest: () => button,
    click() {
      stats.clicks++;
      if (action === "toggle") playing = !playing;
      else title = "After";
    }
  };
  const document = {
    querySelectorAll(selector) {
      const expected = action === "toggle" ? (playing ? "PAUSE_BUTTON" : "PLAY_BUTTON") :
        action.toUpperCase() + "_BUTTON";
      return !missing && selector.includes(expected) ? [button] : [];
    },
    querySelector: () => null
  };
  const navigator = {
    mediaSession: {
      get playbackState() { return playing ? "playing" : "paused"; },
      get metadata() {
        return {title, artwork: [{src: "https://cover.yandex.net/photo"}]};
      }
    }
  };

  function restartWorker() {
    const storage = {
      async setAccessLevel({accessLevel}) { assert.equal(accessLevel, "TRUSTED_CONTEXTS"); },
      async get(name) { return {[name]: structuredClone(store[name])}; },
      async set(entries) {
        const result = entries.vapepetCommandLedger?.[command.Id]?.result;
        if (result && stats.rejectFinishStorage || !result && stats.rejectClaimStorage) throw Error("simulated storage failure");
        Object.assign(store, structuredClone(entries));
      }
    };
    const fetch = async (target, options) => {
      if (target !== "http://127.0.0.1:37196/music") {
        stats.coverPending++;
        return new Promise(() => {}); // Never complete artwork while commands go through.
      }
      assert.equal(options.headers.Authorization, "Bearer " + store.bridgeKey);
      const state = JSON.parse(options.body);
      assert.equal(state.Protocol, 3);
      assert.equal(state.Tab, command.Tab);
      if (state.CommandId) {
        stats.acknowledgments.push(state);
        if (stats.loseAck) { stats.loseAck = false; throw Error("request containing ACK lost"); }
        stats.accepted = state;
        if (stats.loseReply) { stats.loseReply = false; throw Error("HTTP response after ACK lost"); }
      }
      return {ok: true, json: async () => stats.accepted ? null : command};
    };
    runInNewContext(workerSource, {fetch, URL, AbortSignal, console: quiet,
      chrome: {storage: {local: storage}, runtime: {onMessage: {addListener(handler) { onMessage = handler; }}}}});
  }

  function restartDocument() {
    const sender = {tab: {id: 4}, url, documentId: "test-document-" + (++documentNumber)};
    const sendMessage = message => {
      if (message.type === "vapepet-finish" && stats.interceptFinish) throw Error("document reloaded after action");
      return new Promise(resolve => {
        if (!onMessage(structuredClone(message), sender, resolve)) resolve(null);
      });
    };
    runInNewContext(playerSource, {document, navigator, location: {hostname: "music.yandex.ru"},
      getComputedStyle: () => ({visibility: "visible"}), console: quiet,
      setInterval(poll) { tabPoll = poll; }, chrome: {runtime: {id: "test", sendMessage}}});
  }

  return {stats, restartWorker, restartDocument, async poll() { tabPoll(); await drain(); }};
}

for (const action of ["next", "previous", "toggle"]) {
  test(action + " executes once after lost ACK and both restarts", async () => {
    const rig = bridge(action);
    rig.restartWorker();
    rig.restartDocument();
    await drain();
    assert.equal(rig.stats.clicks, 1);
    assert.equal(rig.stats.coverPending, 1);
    rig.stats.loseAck = true;
    await rig.poll();
    assert.equal(rig.stats.accepted, null);
    assert.equal(rig.stats.acknowledgments[0].CommandStatus, "clicked");
    rig.restartWorker();
    rig.restartDocument();
    await drain();
    await rig.poll();
    assert.equal(rig.stats.clicks, 1);
    assert.equal(rig.stats.accepted.CommandStatus, "clicked");
    assert.equal(rig.stats.accepted.CommandObserved, true);
  });

  test(action + " lost response after accepted ACK does not repeat", async () => {
    const rig = bridge(action);
    rig.restartWorker();
    rig.restartDocument();
    await drain();
    rig.stats.loseReply = true;
    await rig.poll();
    rig.restartWorker();
    rig.restartDocument();
    await drain();
    assert.equal(rig.stats.clicks, 1);
    assert.equal(rig.stats.acknowledgments.length, 1);
  });

  for (const fault of ["interceptFinish", "rejectFinishStorage"]) {
    test(action + " reports unknown for interrupted completion (" + fault + ")", async () => {
      const rig = bridge(action);
      rig.stats[fault] = true;
      rig.restartWorker();
      rig.restartDocument();
      await drain();
      assert.equal(rig.stats.clicks, 1);
      rig.stats[fault] = false;
      rig.restartWorker();
      rig.restartDocument();
      await drain();
      await rig.poll();
      assert.equal(rig.stats.clicks, 1);
      assert.equal(rig.stats.accepted.CommandStatus, "unknown");
      assert.equal(rig.stats.accepted.CommandObserved, false);
    });
  }
}

test("no action if claim could not be saved", async () => {
  const rig = bridge("next");
  rig.stats.rejectClaimStorage = true;
  rig.restartWorker();
  rig.restartDocument();
  await drain();
  assert.equal(rig.stats.clicks, 0);
  assert.equal(rig.stats.acknowledgments.length, 0);
});

for (const status of ["rejected", "expired"]) {
  test(status + " is acknowledged without an effect", async () => {
    const rig = bridge("previous", {missing: status === "rejected", expired: status === "expired"});
    rig.restartWorker();
    rig.restartDocument();
    await drain();
    await rig.poll();
    assert.equal(rig.stats.clicks, 0);
    assert.equal(rig.stats.accepted.CommandStatus, status);
    assert.equal(rig.stats.accepted.CommandObserved, false);
  });
}
