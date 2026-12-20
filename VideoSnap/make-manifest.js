// Eenmalig gebruikt: maakt manifest.json met een vaste sleutel, zodat de extensie op elke pc hetzelfde id heeft
// (het hulpprogramma laat alleen dat id toe).
const crypto = require('crypto'), fs = require('fs'), path = require('path');
const at = f => path.join(__dirname, f);
if (fs.existsSync(at('extension/manifest.json'))) { console.log('manifest.json bestaat al'); process.exit(); }
const { publicKey } = crypto.generateKeyPairSync('rsa', {
  modulusLength: 2048, publicKeyEncoding: { type: 'spki', format: 'der' }, privateKeyEncoding: { type: 'pkcs8', format: 'pem' },
});
const hash = crypto.createHash('sha256').update(publicKey).digest().subarray(0, 16);
const id = [...hash].map(b => String.fromCharCode(97 + (b >> 4), 97 + (b & 15))).join('');
const icons = { 16: 'icon16.png', 32: 'icon32.png', 48: 'icon48.png', 128: 'icon128.png' };
const pages = ['http://*/*', 'https://*/*'];
fs.writeFileSync(at('extension/manifest.json'), JSON.stringify({
  manifest_version: 3, name: 'Side Video', version: '1.0.0',
  description: 'Video op volle hoogte op een ultrawide scherm, zonder zwarte balken, met de rest van het scherm vrij.',
  key: publicKey.toString('base64'), minimum_chrome_version: '116',
  permissions: ['nativeMessaging', 'storage', 'scripting', 'contextMenus'], host_permissions: pages,
  background: { service_worker: 'background.js' },
  action: { default_title: 'Video zonder zwarte balken (Side Video)', default_icon: icons }, icons,
  content_scripts: [{ matches: pages, js: ['content.js'], run_at: 'document_start' }],
}, null, 2) + '\n');
fs.writeFileSync(at('extension-id.txt'), id + '\n');
console.log(id);
