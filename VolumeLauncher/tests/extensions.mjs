// node VolumeLauncher/tests/extensions.mjs "[\"C:/path/extension\"]" [--bump]   (--bump gives a version 99 to copies with renew.js; never use it on the real folders)
// Loads the extensions in a hidden Chrome of its own (empty profile) and lists the errors Chrome keeps for them.
import {spawn} from 'child_process';import fs from 'fs';import os from 'os';import path from 'path';import http from 'http';
const dirs=JSON.parse(process.argv[2]);const bump=process.argv.includes('--bump');
const prof=fs.mkdtempSync(path.join(os.tmpdir(),'ext-test-'));
const srv=http.createServer((q,r)=>{r.setHeader('content-type','text/html');r.end('<title>t</title><video></video>')}).listen(0,'127.0.0.1');
const p=spawn('C:/Program Files/Google/Chrome/Application/chrome.exe',['--headless=new','--remote-debugging-pipe','--enable-unsafe-extension-debugging','--user-data-dir='+prof,'--no-first-run','about:blank'],{stdio:['ignore','ignore','ignore','pipe','pipe']});
let id=0,buf='';const wait=new Map();p.stdio[4].on('data',d=>{buf+=d;let i;while((i=buf.indexOf('\0'))>=0){const m=JSON.parse(buf.slice(0,i));buf=buf.slice(i+1);if(m.id&&wait.has(m.id)){wait.get(m.id)(m);wait.delete(m.id)}}});
const cdp=(method,params={},sessionId)=>new Promise(r=>{wait.set(++id,r);p.stdio[3].write(JSON.stringify({id,method,params,sessionId})+'\0')});
const sleep=ms=>new Promise(r=>setTimeout(r,ms));setTimeout(()=>{console.log('TIMEOUT');p.kill();process.exit(1)},75000);
const page=async url=>{const t=(await cdp('Target.createTarget',{url})).result.targetId;const s=(await cdp('Target.attachToTarget',{targetId:t,flatten:true})).result.sessionId;return async e=>{const r=await cdp('Runtime.evaluate',{expression:e,awaitPromise:true,returnByValue:true},s);return r.result?.result?.value??r.result?.exceptionDetails?.exception?.description??JSON.stringify(r)}};
try{
 const ext=await page('chrome://extensions');await sleep(1500);
 console.log('dev',await ext("chrome.developerPrivate.updateProfileConfiguration({inDeveloperMode:true}).then(()=>1)"));
 const ids={};for(const d of dirs){const r=await cdp('Extensions.loadUnpacked',{path:d});ids[path.basename(d)]=r.result?.id;console.log('load',path.basename(d),r.result?.id||r.error?.message)}
 const info=()=>ext("chrome.developerPrivate.getExtensionsInfo().then(l=>l.map(e=>({n:e.name,v:e.version,state:e.state,man:(e.manifestErrors||[]).map(x=>x.message),run:(e.runtimeErrors||[]).map(x=>x.message+' @'+(x.source||'').split('/').pop()+' x'+x.occurrences)})))");
 for(const u of ['http://127.0.0.1:'+srv.address().port+'/','https://www.youtube.com/','https://www.netflix.com/','https://www.motogp.com/en'])await page(u);
 await sleep(12000);for(const e of await info())console.log(JSON.stringify(e));
 if(bump){for(const d of dirs){const f=d+'/manifest.json';const s=fs.readFileSync(f,'utf8');if(/renew/.test(fs.readFileSync(d+'/background.js','utf8')))fs.writeFileSync(f,s.replace(/("version": ")[^"]+/,'$1'+'99.0'))}
  await page('http://127.0.0.1:'+srv.address().port+'/again');await sleep(27000);await page('http://127.0.0.1:'+srv.address().port+'/b');await sleep(12000);console.log('after new version');for(const e of await info())console.log(JSON.stringify(e))}
}catch(e){console.log('ERR',e)}
p.kill();srv.close();await sleep(800);try{fs.rmSync(prof,{recursive:true,force:true})}catch{};process.exit(0);
