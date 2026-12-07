const key = document.querySelector("#key");
const status = document.querySelector("#status");

document.querySelector("form").addEventListener("submit", async event => {
  event.preventDefault();
  const bridgeKey = key.value.trim();
  if (!/^[0-9a-f]{64}$/i.test(bridgeKey)) return;
  try {
    await chrome.storage.local.setAccessLevel({accessLevel: "TRUSTED_CONTEXTS"});
    await chrome.storage.local.set({bridgeKey});
    key.value = "";
    status.textContent = "Ключ сохранён. Обновите открытую вкладку Яндекс Музыки.";
  } catch {
    status.textContent = "Не удалось сохранить ключ. Попробуйте ещё раз.";
  }
});
