const $ = selector => document.querySelector(selector);
const $$ = selector => [...document.querySelectorAll(selector)];
const icons = {
  chat: '<svg viewBox="0 0 48 48"><path fill="white" d="M9.5 29A15 13 0 1 1 34 20C24 18 16 25 17 33l-3.1-.8L8 35Z"/><path fill="white" d="M29.5 20.9C36.8 20.9 42 25.5 42 31.1c0 3-1.5 5.6-4.1 7.7l1 4.2-5-2.4c-8.6 2.4-15.8-3.1-15.8-9.4 0-5.6 5.1-10.3 11.4-10.3Z"/><g fill="#07bf60"><circle cx="14.5" cy="18" r="1.9"/><circle cx="24.6" cy="18" r="1.9"/><circle cx="26" cy="28.8" r="1.55"/><circle cx="34.3" cy="28.8" r="1.55"/></g></svg>',
  calendar: '<em>周三</em>18',
  mail: '<svg viewBox="0 0 48 48"><rect x="6" y="11" width="36" height="26" rx="4" fill="#fff"/><path fill="none" stroke="#2296ff" stroke-width="1.8" d="m5 13 17 13q2 1.6 4 0l17-13M6 35l12-11m24 11L30 24"/></svg>'
};
const messages=[
  ['chat','微信','林晓','周末一起去看海吧！','现在'],
  ['calendar','日历','产品设计评审','10:00 – 11:00 · 3 楼会议室','2 分钟前'],
  ['mail','邮件','陈嘉宁','新的设计稿已发出，请查收。','5 分钟前']
];
function notice([icon,app,name,body,time],phone=false){
  return `<div class="notice"><div class="icon ${icon}">${icons[icon]}</div><div class="copy">
    <time>${time}</time>${phone ? '' : '<div class="app">'+app+'</div>'}
    <strong>${name}</strong>${body?'<div>'+body+'</div>':''}</div></div>`;
}
const signals='<svg viewBox="0 0 88 15" fill="currentColor"><path d="M0 9h3v5H0zm5-3h3v8H5zm5-3h3v11h-3zm5-3h3v14h-3zm11 4q9-8 18 0l-2 2q-7-6-14 0zm3 4q6-6 12 0l-2 2q-4-4-8 0zm3 3q3-3 6 0l-3 4z"/><rect x="52" y="1.4" width="29" height="12.2" rx="3" fill="none" stroke="currentColor" stroke-width="1.5"/><rect x="54" y="3.4" width="24" height="8.2" rx="1.8"/><path d="M83 5q4 2 0 5Z"/></svg>';
const shortcuts='<svg viewBox="0 0 36 36"><circle cx="18" cy="18" r="18" fill="#13102366"/><path d="M14 10h8v2h-8zm0 3h8l-2 4v8a2 2 0 0 1-4 0v-8Z" fill="white"/></svg><svg viewBox="0 0 36 36"><circle cx="18" cy="18" r="18" fill="#13102366"/><path d="M9 15q0-2 2-2h3l2-3h4l2 3h3q2 0 2 2v8q0 2-2 2H11q-2 0-2-2Z" fill="white"/><circle cx="18" cy="19" r="4" fill="#544b70"/></svg>';
for(const stage of $$('.devices')){
  stage.innerHTML=`
    <div class="laptop">
      <div class="screen">
        <div class="stack">${messages.map(m=>notice(m)).join('')}</div>
        <div class="taskbar"><div class="apps"><svg><use href="#win"/></svg>
         <svg viewBox="0 0 20 20" fill="none" stroke="#253046" stroke-width="1.8"><circle cx="11.5" cy="8.5" r="6.5"/><path d="m7 13-6 6"/></svg>
         <i class="folder"></i><i class="edge"></i><img src="assets/inow.png" alt=""></div>
         <div class="tray">⌃　${signals}<span>9:41<br>2025/6/18</span></div>
        </div>
      </div>
    </div>
    <div class="base"></div>
    <div class="phone">
      <i></i><i></i><i></i><i></i>
      <div class="lock">
        <div class="island"></div><div class="signal">${signals}</div>
        <div class="date">6月18日 星期三</div><div class="clock">9:41</div>
        <div class="stack">${messages.map(m=>notice(m,true)).join('')}</div>
        <div class="tools">${shortcuts}</div><div class="home"></div>
      </div>
    </div>`;
}
function choose(button){
  for(const item of button.parentNode.children) item.setAttribute('aria-pressed',String(item===button));
}
const notes={
  center:'按应用筛选或搜索正文，搜索时自动展开匹配的消息。',
  dark:'可跟随 Windows 切换外观，也可以单独选择浅色或深色。',
  settings:'从每组第一条开始计时，可选择 1、5、15 或 30 分钟。'
};
for(const button of $$('[data-view]'))button.onclick=()=>{
  choose(button);
  $('#viewNote').textContent=notes[button.dataset.view];
  $$('.screens img').forEach(img=>img.setAttribute('aria-hidden',String(img.id!==button.dataset.view)));
};
const foldDemo=$('#foldDemo');
const copyMark='<svg class="copy-mark" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.45"><rect x="1" y="5" width="9" height="10" rx="2"/><path d="M5 5V3a2 2 0 0 1 2-2h6a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2h-3"/></svg>';
$('#sampleCards').innerHTML=[
  ['林晓','012305'+copyMark,'现在'],
  ['林晓','发给你了。','1 分钟前'],
  ['林晓','刚收到了。','3 分钟前'],
  ['苏宁','兑换码：WEEK-ENDS-0038'+copyMark,'6 分钟前'],
  ['开发讨论','API 密钥：•••• e002'+copyMark,'9 分钟前']
].map(([name,body,time])=>notice(['chat','微信',name,body,time])).join('');
function showStack(open){
  const stage=$('#chatSample');
  stage.classList.toggle('open',open);
  $('#sampleCards .app').textContent=open?'微信':'微信 · 3 条通知';
  $('#foldOpen').hidden=open;
  $('#foldLess').disabled=!open;
  $$('#sampleCards .notice').slice(1,3).forEach(n=>n.setAttribute('aria-hidden',String(!open)));
  foldDemo.setAttribute('aria-expanded',String(open));
  foldDemo.textContent=open?'收起这组通知':'展开这组通知';
}
showStack(false);
$('#foldOpen').onclick=()=>showStack(true);
$('#foldLess').onclick=()=>showStack(false);
foldDemo.onclick=()=>{
  const open=foldDemo.getAttribute('aria-expanded')!=='true';
  showStack(open);
};
const zoom=$('#zoom'),viewer=$('.image-view');
$('.screens').onclick=()=>{
  const selected=$('.screens img:not([aria-hidden=true])');
  const image=viewer.querySelector('img');
  image.src=selected.src;
  image.alt=selected.alt;
  zoom.showModal();
  viewer.scrollLeft=(viewer.scrollWidth-viewer.clientWidth)/2;
};
zoom.onclick=e=>{if(e.target===zoom)zoom.close()};
for(const button of $$('[data-private]'))button.onclick=()=>{
  choose(button);
  const level=Number(button.dataset.private), m=messages[0].slice();
  if(level===0)m[2]='收到一条新消息';
  if(level<2)m[3]='';
  $('#privateNote').innerHTML=notice(m);
};
$('[data-private="1"]').click();
const menu=$('#menu');
function toggleMenu(open){
  menu.setAttribute('aria-expanded',String(open));
  $('header').classList.toggle('expanded',open);
}
menu.onclick=e=>{
  const open=menu.getAttribute('aria-expanded')!=='true';
  toggleMenu(open);
  if(open && e.detail===0) $('#links a').focus();
};
document.addEventListener('click',e=>{if(!menu.contains(e.target))toggleMenu(false)});
document.addEventListener('keydown',e=>{
  if(e.key==='Escape' && menu.getAttribute('aria-expanded')==='true'){
    toggleMenu(false);
    menu.focus();
  }
});
const demo=$('#demo'),pause=$('#pause'),title=$('#demoTitle');
$('#demo .screen').insertAdjacentHTML('beforeend','<img class="history" alt="" src="assets/center.png">');
for (const time of $$('#demo time'))time.textContent='现在';
const reduced=matchMedia('(prefers-reduced-motion: reduce)');
let start=0,elapsed=0,frame=0,playing=false;
const scenes=['iPhone 收到新通知','通过蓝牙传到电脑','通知悬浮在桌面','到时自动收起','历史通知可在本机查看'];
function paint(){
  const t=elapsed/1000;
  const scene=scenes[t<1.3?0:t<2.4?1:t<6?2:t<8?3:4];
  if(title.textContent!==scene)title.textContent=scene;
  const progress=Math.max(0,Math.min(1,(t-7.9)*3));
  const history=$('#demo .history');
  history.style.opacity=progress;
  history.style.transform=reduced.matches?'none':'scale('+(0.93+0.07*progress)+')';
  for (const target of ['phone','laptop']){
    const pc=target==='laptop';
    $$('#demo .'+target+' .notice').forEach((node,i)=>{
      const enter=Math.min(1,Math.max(0,(t-.35-i*1.24-(pc?1.05:0))/.34));
      const leave=pc?Math.min(1,Math.max(0,(t-6-i*.65)/.36)):0;
      node.style.opacity=enter-leave;
      const shift=pc?Math.min(i,Math.max(0,(t-6)/.65))*111:0;
      node.style.transform=reduced.matches?'none':`translateY(${-38*(1-enter+leave)-shift}%)`;
    });
  }
  $('#demo .player-controls i').style.transform='scaleX('+(elapsed/10000)+')';
}
function stop(){
  cancelAnimationFrame(frame);playing=false;pause.textContent=elapsed>=10000?'再看一次':'继续';
}
function tick(now){
  elapsed=Math.min(10000,Math.max(0,now-start));paint();
  if(elapsed<10000)frame=requestAnimationFrame(tick);else stop();
}
function play(reset){
  stop();if(reset||elapsed>=10000)elapsed=0;
  start=performance.now()-elapsed;playing=true;pause.textContent='暂停';tick(performance.now());
}
$('#watch').onclick=()=>{demo.showModal();play(true);};
pause.onclick=()=>playing?stop():play(false);
$('#replay').onclick=()=>play(true);
$('#close').onclick=()=>demo.close();
demo.onclick=e=>{if(e.target===demo)demo.close()};
demo.onclose=stop;
