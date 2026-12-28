// Takes a new version by itself: Chrome keeps running the old one until the extension is reloaded, also when the files
// in its folder are new. idle() says whether a reload disturbs nobody now.
function renewWhen(idle) {
  let looked = 0;
  const ready = () => fetch(chrome.runtime.getURL('manifest.json'), { cache: 'no-store' }).then(r => r.json()).then(m => m.version, () => null);
  const look = async () => {
    if (Date.now() - looked < 20000) return;
    looked = Date.now();
    const now = chrome.runtime.getManifest().version, next = await ready();
    if (!next || next === now || !idle()) return;
    await new Promise(r => setTimeout(r, 5000)); // the other files may still be on their way
    if (await ready() === next && idle()) chrome.runtime.reload();
  };
  chrome.tabs.onUpdated.addListener(look);
  chrome.tabs.onActivated.addListener(look);
  look();
}
