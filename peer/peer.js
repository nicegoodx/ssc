'use strict';
const desktop = !!window.chrome?.webview;
const enc = new TextEncoder(), dec = new TextDecoder();
const bytes = s => Uint8Array.from(atob(s), c => c.charCodeAt(0));
function b64(data) {
  let s = '';
  for (let i = 0; i < data.length; i += 8192) s += String.fromCharCode(...data.subarray(i, i+8192));
  return btoa(s);
}
async function transform(data, stream) {
  return new Uint8Array(await new Response(new Blob([data]).stream().pipeThrough(stream)).arrayBuffer());
}
const pack = data => transform(enc.encode(data), new CompressionStream('deflate'));
const unpack = async data => dec.decode(await transform(data, new DecompressionStream('deflate')));
const pending = new Map();
let seq = 0;
function host(op, values = {}) {
  return new Promise((ok, fail) => {
    const id = ++seq;
    pending.set(id, {ok, fail});
    chrome.webview.postMessage({op, id, ...values});
  });
}
if (desktop) chrome.webview.addEventListener('message', e => {
  const {id, result, error} = e.data;
  const call = pending.get(id);
  if (!call) return;
  pending.delete(id);
  if (error) call.fail(Error(error)); else call.ok(result);
});
function status(text, state = '') {
  if (desktop) chrome.webview.postMessage({op:'status', text, state});
  else phoneStatus(text, state);
}
let peer, channel, timer, client, secret, topic, answered = false, stopped = false;
function stop(text) {
  if (stopped) return;
  stopped = true;
  clearTimeout(timer);
  if (client) client.end(true);
  if (peer) peer.close();
  if (desktop) chrome.webview.postMessage({op:'abort'});
  else if (window.Phone) Phone.abort();
  status(text || '连接已断开，请重新配对', 'failed');
}
function fail(error) { stop(error?.message || '传输失败，请重新配对'); }
function createPeer() {
  peer = new RTCPeerConnection({iceServers:[{urls:'stun:stun.cloudflare.com:3478'}]});
  peer.onconnectionstatechange = () => {
    if (['failed','closed'].includes(peer.connectionState)) stop('无法直连，请检查网络或改用无线直连');
  };
}
async function gather(description) {
  await peer.setLocalDescription(description);
  if (peer.iceGatheringState !== 'complete') await new Promise(resolve => {
    const done = () => { clearTimeout(t); peer.onicegatheringstatechange = null; resolve(); };
    const t = setTimeout(done, 6200);
    peer.onicegatheringstatechange = () => { if (peer.iceGatheringState === 'complete') done(); };
  });
  return peer.localDescription.sdp;
}
async function keys(raw) {
  secret = await crypto.subtle.importKey('raw',raw,'AES-GCM',false,['encrypt','decrypt']);
  const hash = new Uint8Array(await crypto.subtle.digest('SHA-256',raw));
  topic = 'sschan/v2/' + b64(hash.slice(0,18)).replaceAll('/','_').replaceAll('+','-');
}
// The optional public topic carries one encrypted answer. It never handles file traffic.
function pairService(answer) {
  try {
    const conn = client = mqtt.connect('wss://broker.emqx.io:8084/mqtt',{
      clean:true, timerVariant:'native', reconnectPeriod:0, connectTimeout:8500, clientId:'sc'+crypto.randomUUID().slice(0,16)
    });
    conn.on('error',()=>conn.end(true));
    conn.on('close',()=>{
      if (!answered && !stopped && channel?.readyState !== 'open')
        status('自动配对不可用，请手动粘贴手机回码','manual');
    });
    conn.on('connect',()=>{
      if (answer) conn.publish(topic,answer,{qos:1,retain:false},()=>{answered=true;conn.end();});
      else conn.subscribe(topic,{qos:1},err=>{
        if (err) conn.end(true);
        else status('用安卓端扫码，也可手动粘贴回码','waiting');
      });
    });
    if (!answer) conn.on('message',(name,body)=>{
      if (name === topic && body.length < 20000) acceptAnswer(body.toString(),true);
    });
  } catch { status('请手动粘贴手机回码','manual'); }
}
function waitConnection() {
  clearTimeout(timer);
  timer = setTimeout(()=>stop('未能直连，请检查网络限制或改用无线直连'), 65000);
}
async function offer(automatic) {
  try {
    createPeer();
    bind(peer.createDataChannel('files'));
    const raw = crypto.getRandomValues(new Uint8Array(32));
    await keys(raw);
    status('正在收集直连地址…','gather');
    const sdp = await gather(await peer.createOffer());
    if (stopped) return;
    const invitation = ['SC2',automatic?'A':'M',b64(raw),b64(await pack(sdp))].join('.');
    await host('invite',{invitation,publicAddress:sdp.includes(' typ srflx ')});
    timer = setTimeout(()=>stop('配对已过期，请重新生成二维码'),180000);
    if (automatic) pairService(null);
    else status('请将手机回码粘贴到电脑','manual');
  } catch (e) { fail(e); }
}
async function join(code) {
  try {
    const [prefix, mode, raw, data] = code.trim().split('.');
    if (prefix !== 'SC2' || !data || raw.length !== 44 || data.length > 18000)
      throw Error('请扫描电脑“跨网直传”的二维码');
    await keys(bytes(raw));
    createPeer();
    peer.ondatachannel = e => bind(e.channel);
    status('正在准备回码…','gather');
    await peer.setRemoteDescription({type:'offer',sdp:await unpack(bytes(data))});
    const sdp = await gather(await peer.createAnswer());
    const iv = crypto.getRandomValues(new Uint8Array(12));
    const ciphertext = await crypto.subtle.encrypt({name:'AES-GCM',iv},secret,await pack(sdp));
    const answer = 'SC2R.' + b64(iv) + '.' + b64(new Uint8Array(ciphertext));
    if (stopped) return;
    showAnswer(answer,mode === 'A');
    waitConnection();
    if (mode === 'A') pairService(answer);
  } catch (e) { fail(e); }
}
async function acceptAnswer(code, automatic = false) {
  if (answered || stopped) return;
  try {
    const [prefix,iv,data] = code.trim().split('.');
    if (prefix !== 'SC2R' || !data || data.length > 18000) throw Error();
    const plain = await crypto.subtle.decrypt({name:'AES-GCM',iv:bytes(iv)},secret,bytes(data));
    const sdp = await unpack(new Uint8Array(plain));
    if (answered || stopped) return;
    answered = true;
    if (client) client.end(true);
    await peer.setRemoteDescription({type:'answer',sdp});
    if (channel.readyState !== 'open') {status('正在建立直连…','connecting'); waitConnection();}
  } catch {
    if (!automatic) status('回码不匹配，请重新复制','manual');
  }
}
function bind(dc) {
  channel = dc;
  dc.binaryType = 'arraybuffer';
  dc.onclose = () => stop();
  dc.onerror = () => stop('连接异常，请重新配对');
  let order = Promise.resolve();
  dc.onmessage = e => { order = order.then(()=>{if(!stopped)return handle(e.data);}).catch(fail); };
  dc.onopen = () => {
    clearTimeout(timer);
    if (client) client.end(true);
    status('已直连','open');
    if (desktop) refreshList().catch(fail);
  };
}
function send(type, fields={}) { channel.send(JSON.stringify({type,...fields})); }
async function refreshList() {
  if (channel?.readyState === 'open') send('list',{files:await host('list')});
}
let receiving = null, sending = null, requested = null;
function progress(name, count, total) {
  const percent = total ? Math.floor(count*100/total) : 100;
  if (desktop) status('传输中  '+percent+'%','transfer');
  else phoneProgress(name, percent);
}
async function transmit(meta, file) {
  if (sending || receiving) throw Error('正在传输其他文件');
  const state = sending = {ack:0};
  send('begin', meta);
  let pos=0;
  while (pos < meta.size) {
    while (!stopped && (pos - state.ack >= 1048576 || channel.bufferedAmount > 1048576))
      await new Promise(resolve=>setTimeout(resolve,10));
    if (stopped) return;
    const data = desktop ? bytes(await host('read')) :
      new Uint8Array(await file.slice(pos,pos+32768).arrayBuffer());
    if (!data.length || pos+data.length > meta.size) throw Error('文件大小已变化，请重新添加');
    channel.send(data);
    pos+=data.length;
    if (pos % 262144===0 || pos===meta.size) progress(meta.name,pos,meta.size);
  }
  send('end');
}
async function handle(data) {
  if (typeof data !== 'string') {
    const f = receiving;
    if (!f || data.byteLength > 32768 || (f.count += data.byteLength) > f.size) throw Error('接收长度异常');
    const chunk = b64(new Uint8Array(data));
    if (desktop) await host('write',{chunk});
    else if (!Phone.write(chunk)) throw Error('手机保存失败，请检查剩余空间');
    if (f.count-f.last >= 262144 || f.count === f.size) {
      f.last = f.count;
      send('ack',{count:f.count});
      progress(f.name,f.count,f.size);
    }
    return;
  }
  const m = JSON.parse(data);
  if (desktop && m.type === 'get') {
    if (sending || receiving) throw Error('传输忙');
    const info = await host('open',{fileId:m.id});
    if (!info) return send('missing');
    transmit(info).catch(fail);
  } else if (!desktop && m.type === 'list') renderList(m.files);
  else if (!desktop && m.type === 'missing') {
    requested = null;
    finish('文件已移除，请重新选择');
  } else if (m.type === 'begin') {
    if (receiving || sending || !Number.isSafeInteger(m.size) || m.size < 0) throw Error('无效的传输请求');
    if (desktop) await host('create',{name:m.name,size:m.size});
    else {
      if (!requested || m.id !== requested.id || m.name !== requested.name || m.size !== requested.size)
        throw Error('文件已变更，请在电脑上重新添加');
      if (!Phone.begin(m.name,m.size)) throw Error('无法在手机下载目录中保存文件');
    }
    receiving = {name:m.name,size:m.size,count:0,last:0};
    progress(m.name,0,m.size);
  } else if (m.type === 'ack' && sending) sending.ack = m.count;
  else if (m.type === 'end' && receiving) {
    if (receiving.count !== receiving.size) throw Error('文件不完整');
    const saved = desktop ? await host('commit') : Phone.complete();
    if (!saved) throw Error('保存失败');
    receiving = requested = null;
    send('saved',{name:saved});
    if (desktop) status('已直连','open');
    else finish('已保存到下载/随手传 · '+saved);
  } else if (m.type === 'saved' && sending) {
    sending = null;
    if (desktop) {await host('close'); status('已直连','open');}
    else finish('电脑已收到 · '+m.name);
  } else throw Error('传输状态不匹配，请重新配对');
}
