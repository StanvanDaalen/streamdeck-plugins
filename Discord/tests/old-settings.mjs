// Run before installing: dials and keys with settings from older versions, empty and half filled in, must keep working.
// Build first (install.ps1's dotnet build line), then: node Discord/tests/old-settings.mjs [folder with DiscordControl.exe]
// It starts the plugin against a made-up Discord and a made-up Stream Deck; your own Discord and login are not touched.
// All names and ids here are invented. (1.3.0 kept crashing on a dial with gestures of its own and no Controls choice.)
import net from 'node:net';
import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn, execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url)), built = path.resolve(process.argv[2] || path.join(here, '..', 'out'));
const images = process.argv[3]; // optional: a file to write every picture to, to compare two versions
const id = crypto.randomBytes(4).toString('hex'), dir = fs.mkdtempSync(path.join(os.tmpdir(), 'discord-test-'));
const sleep = ms => new Promise(r => setTimeout(r, ms));

// The plugin finds its icons and layouts beside its bin folder.
fs.cpSync(path.join(here, '..', 'sdPlugin'), path.join(dir, 'plugin'), { recursive: true });
fs.cpSync(built, path.join(dir, 'plugin', 'bin'), { recursive: true });
fs.mkdirSync(path.join(dir, 'data'));
const lock = text => execFileSync('powershell', ['-NoProfile', '-Command',
  `Add-Type -A System.Security; [Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes('${text}'),$null,'CurrentUser'))`]).toString().trim();
const made = lock('made-up');
fs.writeFileSync(path.join(dir, 'data', 'discord.json'), JSON.stringify({ Mode: 'rpc', ClientId: '1', Secret: made, Access: made, Refresh: '', Expires: '2099-01-01T00:00:00Z' }));

// ---------- the settings ----------
const calls = [{ guild: '100', guildName: 'Example server', id: '101', name: 'Living room' }, { guild: '200', guildName: 'Second server', id: '201', name: 'General' }];
const own = { calls, dialId: 'example', guildId: '100', voiceChannelId: '101', holdAction: 'personmute', touchHoldAction: 'leave', pressTurn: 'output', join: 'selected', lobbyStyle: 'backdrop', serverLogo: 'both', talkColor: '#23A55A' };
const D = 'com.stan.discord.', tests = []; // [action, settings, what the panel must say]
const add = (action, settings, want) => tests.push([D + action, settings, want]);
add('dial', own, { controls: 'custom', singleAction: 'mute', doubleAction: 'deafen', holdAction: 'personmute', touchHoldAction: 'leave', pressTurn: 'output' });
add('dial', { ...own, size: 'panel' }, { controls: 'custom', holdAction: 'personmute' });
add('dial', { dialId: 'b' }, { controls: 'recommended', singleAction: 'mute' });
add('dial', { dialId: 'c', calls }, { controls: 'recommended' });
add('dial', { dialId: 'd', pressTurn: 'input' }, { controls: 'custom', pressTurn: 'input' });
add('dial', { dialId: 'e', controls: 'recommended', holdAction: 'leave' }, { controls: 'recommended' });
const fresh = { controls: 'custom', step: '5', pressTurn: 'output', volumeVia: 'mixer', singleAction: 'mute', doubleAction: 'deafen', tripleAction: 'none', holdAction: 'leave', tapAction: 'dial', doubleTapAction: 'dial', touchHoldAction: 'leave' };
add('dial', {}, fresh); // a new dial
add('dial', { dialId: 'f', controls: 'everyone' }, { controls: 'everyone', singleAction: 'people', holdAction: 'mute' }); // new in 1.3.0-1.6.2: stays as it is
const resets = [tests.length, tests.length + 1]; // reset below: these start like a new dial again
add('dial', { dialId: 'g', controls: 'custom', singleAction: 'share', holdAction: 'camera' });
add('dial', { dialId: 'h', controls: 'everyone' });
const gestures = ['singleAction', 'doubleAction', 'tripleAction', 'holdAction', 'tapAction', 'touchHoldAction'];
for (const controls of [undefined, 'everyone', 'recommended', 'custom'])
  for (const g of gestures)
    for (const does of ['none', 'mute', 'people']) add('dial', { dialId: 'x', ...(controls && { controls }), [g]: does }, controls && { controls });
const keys = ['mute', 'deafen', 'call', 'person', 'voice', 'text', 'share', 'camera'];
for (const key of keys) {
  add(key, {}, { keyStyle: 'rim' });
  for (const keyStyle of ['full', 'name', 'icon', 'rim', 'color', 'no such look']) add(key, { keyStyle, calls }, { keyStyle: keyStyle === 'no such look' ? 'full' : keyStyle });
  for (const keyColor of ['#FFE45C', '', 'red', 5]) add(key, { keyStyle: 'color', keyColor }, { keyColor: keyColor === '#FFE45C' ? keyColor : '#5865F2' });
  for (const does of ['noise', 'echo', 'agc', 'ptt', 'leave', 'join', 'text', 'none', 'window', 'nextperson', 'personmute', 'people']) for (const keyStyle of ['full', 'rim', 'color']) add(key, { singleAction: does, keyStyle });
}

// ---------- the made-up Discord ----------
const channel = { id: '101', name: 'Living room', guild_id: '100', voice_states: [['1', 'You'], ['2', 'Robin'], ['3', 'Sam']].map(([id, username]) => ({ user: { id, username }, nick: username, volume: 100, mute: id === '3', voice_state: {} })) };
let voice = { mute: true, deaf: false, input: { volume: 80 }, output: { volume: 100 }, noise_suppression: true, mode: { type: 'VOICE_ACTIVITY' } };
net.createServer(s => {
  let buf = Buffer.alloc(0);
  const say = o => { const b = Buffer.from(JSON.stringify(o)), h = Buffer.alloc(8); h.writeInt32LE(1, 0); h.writeInt32LE(b.length, 4); s.write(Buffer.concat([h, b])); };
  s.on('error', () => {});
  s.on('data', d => {
    buf = Buffer.concat([buf, d]);
    while (buf.length >= 8 && buf.length >= 8 + buf.readInt32LE(4)) {
      const op = buf.readInt32LE(0), n = buf.readInt32LE(4), m = JSON.parse(buf.subarray(8, 8 + n));
      buf = buf.subarray(8 + n);
      if (op === 0) { say({ cmd: 'DISPATCH', evt: 'READY', data: {} }); continue; }
      if (m.cmd === 'SET_VOICE_SETTINGS') voice = { ...voice, ...m.args };
      const data = { AUTHENTICATE: { user: { id: '1', username: 'You' } }, GET_VOICE_SETTINGS: voice, SET_VOICE_SETTINGS: voice, GET_SELECTED_VOICE_CHANNEL: channel, GET_CHANNEL: channel,
        GET_GUILDS: { guilds: [{ id: '100', name: 'Example server' }, { id: '200', name: 'Second server' }] }, GET_CHANNELS: { channels: [{ id: '101', name: 'Living room', type: 2 }] } }[m.cmd] ?? {};
      say({ cmd: m.cmd, evt: null, nonce: m.nonce, data });
    }
  });
}).listen(`\\\\.\\pipe\\test${id}-0`);

// ---------- the made-up Stream Deck ----------
const drawn = {}, panel = {}, saved = {};
let ws;
const send = o => {
  const b = Buffer.from(JSON.stringify(o)), h = b.length < 126 ? Buffer.from([0x81, b.length]) : Buffer.from([0x81, 126, b.length >> 8, b.length & 255]);
  ws.write(Buffer.concat([h, b]));
};
const server = net.createServer(s => {
  let open = false, buf = Buffer.alloc(0), parts = [];
  s.on('error', () => {});
  s.on('data', d => {
    buf = Buffer.concat([buf, d]);
    if (!open) {
      const end = buf.indexOf('\r\n\r\n');
      if (end < 0) return;
      const key = /Sec-WebSocket-Key: (.*)\r\n/i.exec(buf.subarray(0, end + 2))[1];
      s.write('HTTP/1.1 101 X\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: ' + crypto.createHash('sha1').update(key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64') + '\r\n\r\n');
      buf = buf.subarray(end + 4); open = true; ws = s;
    }
    while (buf.length >= 2) {
      let n = buf[1] & 127, at = 2;
      if (n === 126) { if (buf.length < 4) return; n = buf.readUInt16BE(2); at = 4; } else if (n === 127) { if (buf.length < 10) return; n = Number(buf.readBigUInt64BE(2)); at = 10; }
      if (buf.length < at + 4 + n) return;
      const mask = buf.subarray(at, at + 4), text = Buffer.from(buf.subarray(at + 4, at + 4 + n));
      for (let i = 0; i < n; i++) text[i] ^= mask[i & 3];
      const op = buf[0] & 15, last = buf[0] & 128;
      buf = buf.subarray(at + 4 + n);
      if (op > 2) continue;
      parts.push(text);
      if (!last) continue;
      const m = JSON.parse(Buffer.concat(parts)); parts = [];
      if (m.event === 'setImage') drawn[m.context] = m.payload.image;
      if (m.event === 'setFeedback' && m.payload.canvas) drawn[m.context] = m.payload.canvas.value;
      if (m.event === 'setSettings') saved[m.context] = m.payload;
      if (m.event === 'sendToPropertyInspector' && m.payload.discord) panel[m.context] = m.payload;
    }
  });
});
await new Promise(r => server.listen(0, '127.0.0.1', r));
let exit = null, errors = '';
const plugin = spawn(path.join(dir, 'plugin', 'bin', 'DiscordControl.exe'), ['-port', server.address().port, '-pluginUUID', 'u', '-registerEvent', 'registerPlugin', '-info', '{}'],
  { env: { ...process.env, STAN_DISCORD_DIR: path.join(dir, 'data'), STAN_DISCORD_PIPE: `test${id}-`, STAN_DISCORD_REMOTE: 'test' + id, STAN_COVER_PIPE: `Test${id}.`, STAN_DIALSTACK_PIPE: 'Test' + id } });
plugin.stderr.on('data', d => errors += d);
plugin.on('exit', code => exit = code);
for (let i = 0; i < 200 && !ws; i++) await sleep(50);
await sleep(200);
send({ event: 'deviceDidConnect', device: 'D', deviceInfo: { type: 7 } });
tests.forEach(([action, settings], i) => send({ event: 'willAppear', context: 'k' + i, action, device: 'D', payload: { controller: action.endsWith('.dial') ? 'Encoder' : 'Keypad', coordinates: { column: i % 4, row: 0 }, settings } }));
await sleep(7000);
if (exit === null) {
  tests.forEach(([action], i) => send({ event: 'sendToPlugin', context: 'k' + i, action, payload: {} }));
  for (const i of resets) send({ event: 'sendToPlugin', context: 'k' + i, action: D + 'dial', payload: { reset: 'controls' } });
  // The dials from older versions, used as someone would.
  for (let i = 0; i < 6; i++) for (const event of ['dialDown', 'dialUp', 'touchTap']) send({ event, context: 'k' + i, action: D + 'dial', device: 'D', payload: { tapPos: [100, 50] } });
  await sleep(3000);
}

const wrong = [];
if (exit !== null) wrong.push(`the plugin stopped (0x${(exit >>> 0).toString(16)}): ${errors.split('\n').slice(0, 12).join('\n')}`);
else tests.forEach(([action, settings, want], i) => {
  if (resets.includes(i)) {
    for (const [k, v] of Object.entries(fresh)) if (panel['k' + i]?.[k] !== v || saved['k' + i]?.[k] !== v) wrong.push(`after a reset ${k} is ${panel['k' + i]?.[k]}, not ${v}`);
    return;
  }
  const about = `${action} ${JSON.stringify(settings)}: `;
  if (!drawn['k' + i]) wrong.push(about + 'draws nothing');
  for (const [k, v] of Object.entries(want ?? {})) if (panel['k' + i]?.[k] !== v) wrong.push(`${about}${k} is ${panel['k' + i]?.[k]}, not ${v}`);
  for (const [k, v] of Object.entries(settings)) if (saved['k' + i] && JSON.stringify(saved['k' + i][k]) !== JSON.stringify(v)) wrong.push(`${about}${k} was changed to ${JSON.stringify(saved['k' + i][k])}`);
});
if (images) fs.writeFileSync(images, JSON.stringify(tests.map(([action, settings], i) => ({ action, settings, image: drawn['k' + i] }))));
plugin.kill();
await sleep(300);
try { fs.rmSync(dir, { recursive: true, force: true }); } catch { }
console.log(wrong.length ? `FAILED (${wrong.length})\n${wrong.slice(0, 20).join('\n')}` : `OK: ${tests.length} dials and keys`);
process.exit(wrong.length ? 1 : 0);
