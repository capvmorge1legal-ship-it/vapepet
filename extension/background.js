const ledgerKey = "vapepetCommandLedger";
const storageReady = (async () => {
  await chrome.storage.local.setAccessLevel({ accessLevel: "TRUSTED_CONTEXTS" });
  let {bridgeClientId} = await chrome.storage.local.get("bridgeClientId");
  if (!bridgeClientId) {
    bridgeClientId = crypto.randomUUID();
    await chrome.storage.local.set({bridgeClientId});
  }
  return bridgeClientId;
})();
let ledgerOperation = Promise.resolve();

function commandJournal(message, sender) {
  const command = message.command;
  const ownsDocument = entry => entry.tab === sender.tab.id && entry.document === sender.documentId;
  const now = Date.now();
  return (async () => {
    const clientId = await storageReady;
    const current = /^vp3-[0-9a-f]{32}-[0-9]+$/.test(command?.Id);
    const old = /^vp2-[0-9a-f]{12}-[0-9]+$/.test(command?.Id);
    if ((!current && !old) || command.Tab !== clientId + ":" + sender.tab.id || !sender.documentId ||
        (current && !Number.isSafeInteger(command.ExpiresAtUnixMs))) return null;
    const expires = current ? command.ExpiresAtUnixMs : now + 10000;
    const stored = await chrome.storage.local.get(ledgerKey);
    const entries = stored[ledgerKey] || {};
    for (const [id, entry] of Object.entries(entries)) {
      if (entry.expires + 60000 <= now) delete entries[id];
    }
    const entry = entries[command.Id];
    if (message.type === "vapepet-claim") {
      if (entry) {
        return {result: entry.result || {
          id: command.Id, action: command.Action, status: "unknown", detail: "execution interrupted"
        }};
      }
      if (now >= expires) return {result: {
        id: command.Id, action: command.Action, status: "expired", detail: "delivery expired"
      }};
      // Commit the claim before granting permission for a non-idempotent click.
      entries[command.Id] = {expires, tab: sender.tab.id, document: sender.documentId};
      await chrome.storage.local.set({[ledgerKey]: entries});
      return {granted: true};
    }
    if (!entry || !ownsDocument(entry) || entry.result || message.result?.id !== command.Id) return null;
    entry.result = message.result;
    await chrome.storage.local.set({[ledgerKey]: entries});
    return {result: entry.result};
  })();
}

let coverUrl = "";
let coverData = "";
let coverRetryAt = 0;
let coverPending = false;

async function readCover(url) {
  try {
    const imageUrl = new URL(url);
    if (imageUrl.protocol !== "https:" || !/\.(yandex|yastatic)\.net$/i.test(imageUrl.hostname)) return "";
    const response = await fetch(imageUrl, { credentials: "omit", redirect: "error", signal: AbortSignal.timeout(2500) });
    if (!response.ok) return "";
    const image = await createImageBitmap(await response.blob(), {resizeWidth: 128, resizeHeight: 128});
    const canvas = new OffscreenCanvas(128, 128);
    canvas.getContext("2d").drawImage(image, 0, 0);
    image.close();
    const data = new Uint8Array(await (await canvas.convertToBlob({type: "image/jpeg", quality: 0.85})).arrayBuffer());
    return data.length <= 32768 ? btoa(String.fromCharCode(...data)) : "";
  } catch (error) {
    console.log("vapepet bg: cover", error);
    return "";
  }
}

function currentCover(url) {
  if (url !== coverUrl) {
    coverUrl = url;
    coverData = "";
    coverRetryAt = 0;
  }
  // Обложка готовится для следующего опроса и не задерживает команду текущего.
  if (url && !coverData && !coverPending && Date.now() >= coverRetryAt) {
    coverPending = true;
    coverRetryAt = Date.now() + 10000;
    const requested = url;
    void readCover(url).then(data => {
      if (coverUrl === requested) coverData = data;
    }).finally(() => { coverPending = false; });
  }
  return coverData;
}

chrome.runtime.onMessage.addListener((message, sender, reply) => {
  if (!sender.tab || !/^https:\/\/music\.yandex\.(ru|com|kz|by|uz)\//.test(sender.url || "")) return false;
  if (message?.type === "vapepet-claim" || message?.type === "vapepet-finish") {
    const work = ledgerOperation.then(() => commandJournal(message, sender));
    ledgerOperation = work.catch(() => {});
    work.then(reply, () => reply(null));
    return true;
  }
  if (message?.type !== "vapepet-track") return false;
  (async () => {
    const state = message.state;
    state.Tab = (await storageReady) + ":" + sender.tab.id;
    state.Protocol = 3;
    const {bridgeKey} = await chrome.storage.local.get("bridgeKey");
    if (!/^[0-9a-f]{64}$/i.test(bridgeKey || "")) { reply(null); return; }
    state.Cover = currentCover(state.Cover);
    const response = await fetch("http://127.0.0.1:37196/music", {
      method: "POST", headers: {"Authorization": "Bearer " + bridgeKey, "Content-Type": "application/json"},
      body: JSON.stringify(state), signal: AbortSignal.timeout(2000)
    });
    if (!response.ok) console.log("vapepet bg: local server HTTP", response.status);
    reply(response.ok ? await response.json() : null);
  })().catch(error => { console.log("vapepet bg:", error); reply(null); });
  return true;
});
