// "Mute me while Claude listens", against a made-up Discord and Stream Deck; your own Discord and login are not touched.
// Build first (install.ps1's dotnet build line), then: node Discord/tests/auto-mute.mjs
import net from 'node:net';
import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn, execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url)), id = crypto.randomBytes(4).toString('hex');
const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'discord-mute-')), data = path.join(dir, 'data'), listen = path.join(dir, 'listening');
const sleep = ms => new Promise(r => setTimeout(r, ms));
fs.cpSync(path.join(here, '..', 'sdPlugin'), path.join(dir, 'plugin'), { recursive: true });
fs.cpSync(path.join(here, '..', 'out'), path.join(dir, 'plugin', 'bin'), { recursive: true });
fs.mkdirSync(data);
const made = execFileSync('powershell', ['-NoProfile', '-Command',
  "Add-Type -A System.Security; [Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes('made-up'),$null,'CurrentUser'))"]).toString().trim();
fs.writeFileSync(path.join(data, 'discord.json'), JSON.stringify({ Mode: 'rpc', ClientId: '1', Secret: made, Access: made, Refresh: '', Expires: '2099-01-01T00:00:00Z' }));

// ---------- the made-up Discord ----------
let voice = { mute: false, deaf: false, input: { volume: 80 }, output: { volume: 100 } }, sets = [], links = [], discord;
const frame = o => { const b = Buffer.from(JSON.stringify(o)), h = Buffer.alloc(8); h.writeInt32LE(1, 0); h.writeInt32LE(b.length, 4); return Buffer.concat([h, b]); };
const startDiscord = () => new Promise(done => {
  discord = net.createServer(s => {
    let buf = Buffer.alloc(0);
    links.push(s);
    s.on('error', () => {});
    s.on('data', d => {
      buf = Buffer.concat([buf, d]);
      while (buf.length >= 8 && buf.length >= 8 + buf.readInt32LE(4)) {
        const op = buf.readInt32LE(0), n = buf.readInt32LE(4), m = JSON.parse(buf.subarray(8, 8 + n));
        buf = buf.subarray(8 + n);
        if (op === 0) { s.write(frame({ cmd: 'DISPATCH', evt: 'READY', data: {} })); continue; }
        if (m.cmd === 'SET_VOICE_SETTINGS') { voice = { ...voice, ...m.args }; sets.push(m.args); }
        s.write(frame({ cmd: m.cmd, evt: null, nonce: m.nonce, data: { AUTHENTICATE: { user: { id: '1', username: 'You' } }, GET_VOICE_SETTINGS: voice, SET_VOICE_SETTINGS: voice }[m.cmd] ?? {} }));
      }
    });
  }).listen(`\\\\.\\pipe\\test${id}-0`, done);
});
const stopDiscord = () => { links.forEach(s => s.destroy()); links = []; return new Promise(r => discord.close(r)); };
/** You change something in Discord yourself. */
const you = change => { voice = { ...voice, ...change }; links.forEach(s => s.write(frame({ cmd: 'DISPATCH', evt: 'VOICE_SETTINGS_UPDATE', data: voice }))); };

// ---------- the made-up Stream Deck ----------
let ws, plugin;
const server = net.createServer(s => {
  let open = false, head = '';
  s.on('error', () => {});
  s.on('data', d => {
    if (open) return;
    head += d;
    if (!head.includes('\r\n\r\n')) return;
    const key = /Sec-WebSocket-Key: (.*)\r\n/i.exec(head)[1];
    s.write('HTTP/1.1 101 X\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: ' + crypto.createHash('sha1').update(key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64') + '\r\n\r\n');
    open = true; ws = s;
  });
});
await new Promise(r => server.listen(0, '127.0.0.1', r));
const send = o => { const b = Buffer.from(JSON.stringify(o)); ws.write(Buffer.concat([b.length < 126 ? Buffer.from([0x81, b.length]) : Buffer.from([0x81, 126, b.length >> 8, b.length & 255]), b])); };
const startPlugin = async () => {
  ws = null;
  plugin = spawn(path.join(dir, 'plugin', 'bin', 'DiscordControl.exe'), ['-port', server.address().port, '-pluginUUID', 'u', '-registerEvent', 'registerPlugin', '-info', '{}'],
    { env: { ...process.env, STAN_DISCORD_DIR: data, STAN_DISCORD_PIPE: `test${id}-`, STAN_DISCORD_LISTEN: listen, STAN_DISCORD_REMOTE: 'test' + id, STAN_COVER_PIPE: `Test${id}.`, STAN_DIALSTACK_PIPE: 'Test' + id } });
  for (let i = 0; i < 200 && !ws; i++) await sleep(50);
  await sleep(300);
  send({ event: 'willAppear', context: 'k', action: 'com.stan.discord.mute', device: 'D', payload: { controller: 'Keypad', coordinates: { column: 0, row: 0 }, settings: {} } });
  send({ event: 'willAppear', context: 'c', action: 'com.stan.discord.claude', device: 'D', payload: { controller: 'Keypad', coordinates: { column: 1, row: 0 }, settings: {} } });
};
const gone = () => new Promise(r => plugin.exitCode !== null || plugin.signalCode ? r() : plugin.on('exit', r));

const wrong = [];
const until = async (what, test, ms = 9000) => {
  for (const end = Date.now() + ms; Date.now() < end; await sleep(25)) if (test()) { console.log('ok    ' + what); return; }
  console.log('WRONG ' + what); wrong.push(what);
};
const stays = async (what, test) => { await sleep(1300); const ok = test(); console.log((ok ? 'ok    ' : 'WRONG ') + what); if (!ok) wrong.push(what); };
const claude = on => on ? fs.writeFileSync(listen, '') : fs.rmSync(listen, { force: true });
const press = () => { for (const event of ['keyDown', 'keyUp']) send({ event, context: 'c', action: 'com.stan.discord.claude', device: 'D', payload: {} }); };
const turn = on => send({ event: 'sendToPlugin', context: 'k', action: 'com.stan.discord.mute', payload: { autoMute: on } });

await startDiscord(); await startPlugin(); await sleep(1500);
claude(true); await stays('off: nothing happens', () => !voice.mute && !sets.length); claude(false);
turn(true); await sleep(1300);
claude(true); await until('Claude listens: muted', () => voice.mute);
claude(false); await until('Claude stops: microphone on', () => !voice.mute);

you({ mute: true }); sets = [];
claude(true); await sleep(800); claude(false); await stays('muted already: stays muted', () => voice.mute && !sets.length);
you({ mute: false });

claude(true); await until('muted', () => voice.mute); you({ mute: false });
await stays('you unmute meanwhile: stays on', () => !voice.mute);
you({ mute: true }); claude(false); await stays('and mute yourself after that: stays muted', () => voice.mute);
you({ mute: false });

claude(true); await until('muted', () => voice.mute); you({ deaf: true }); await sleep(400); claude(false);
await stays('you deafen meanwhile: left alone', () => voice.mute && voice.deaf); you({ deaf: false });
await until('undeafened: microphone on', () => !voice.mute);

claude(true); await until('muted', () => voice.mute); turn(false); await until('turned off while muted: microphone on', () => !voice.mute);
claude(false); turn(true); await sleep(1300);

claude(true); await until('muted', () => voice.mute); press(); await until('the key, off while Claude listens: microphone on', () => !voice.mute, 1500);
await stays('and it stays on', () => !voice.mute); press(); await until('the key, on again: muted', () => voice.mute, 1500); claude(false); await until('microphone on', () => !voice.mute);

claude(true); await until('muted', () => voice.mute); await stopDiscord(); claude(false); await sleep(500); await startDiscord();
await until('Discord restarts: microphone on', () => !voice.mute, 20000);

claude(true); await until('muted', () => voice.mute); await stopDiscord(); voice.mute = false; await startDiscord();
await until('Discord restarts unmuted while Claude listens: muted again', () => voice.mute, 20000);

plugin.kill(); await gone(); claude(false); await stays('the plugin crashes: muted until it starts again', () => voice.mute);
await startPlugin(); await until('it starts again: microphone on', () => !voice.mute, 15000);

claude(true); await until('muted', () => voice.mute); ws.destroy(); await gone();
await until('Stream Deck stops while Claude listens: microphone on', () => !voice.mute, 1000);

console.log(wrong.length ? `FAILED (${wrong.length})` : 'OK');
try { fs.rmSync(dir, { recursive: true, force: true }); } catch { }
process.exit(wrong.length ? 1 : 0);
