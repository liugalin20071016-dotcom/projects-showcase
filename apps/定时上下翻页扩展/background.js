// 每个标签页一个定时任务：alarm 名为 scroll-<tabId>，状态存在 storage.local 的 jobs 里。
// 用 chrome.alarms 而不是页面里的 setInterval，后台标签页被节流时也能准时触发。

const KEY = 'jobs';
const PREFIX = 'scroll-';

async function getJobs() {
  return (await chrome.storage.local.get(KEY))[KEY] || {};
}

async function setJobs(jobs) {
  await chrome.storage.local.set({ [KEY]: jobs });
}

// 注入到页面里执行，必须自包含。dir: 1 向下，-1 向上；px 为 0 时翻 80% 屏。
function scrollPage(dir, px) {
  const root = document.scrollingElement || document.documentElement;
  const canScroll = (el) => el.scrollHeight - el.clientHeight > 40;
  const hidden = (el) => el && getComputedStyle(el).overflowY === 'hidden';

  let target = null;
  if (canScroll(root) && !hidden(document.documentElement) && !hidden(document.body)) {
    target = root;
  } else {
    // 整页不滚动的网站（内容在某个内部容器里滚），挑面积最大的可滚动容器
    let best = 0;
    for (const el of document.querySelectorAll('body *')) {
      if (!canScroll(el)) continue;
      if (!/(auto|scroll|overlay)/.test(getComputedStyle(el).overflowY)) continue;
      const area = el.clientWidth * el.clientHeight;
      if (area > best) { best = area; target = el; }
    }
  }
  if (!target) return { ok: false };

  const view = target === root ? window.innerHeight : target.clientHeight;
  const step = px > 0 ? px : Math.round(view * 0.8);
  target.scrollBy({ top: dir * step, behavior: 'smooth' });
  return { ok: true, where: target === root ? '整页' : '内部容器' };
}

// 注入到页面里执行：找滚轮该落在哪个点（视口坐标），同时报告页面是否在后台。
function locate() {
  const W = window.innerWidth, H = window.innerHeight;
  const hidden = document.visibilityState === 'hidden';
  const root = document.scrollingElement || document.documentElement;
  const canScroll = (el) => el.scrollHeight - el.clientHeight > 40;
  const noScroll = (el) => el && getComputedStyle(el).overflowY === 'hidden';

  if (canScroll(root) && !noScroll(document.documentElement) && !noScroll(document.body)) {
    return { x: W / 2, y: H / 2, view: H, where: '整页', hidden };
  }
  // 内部滚动容器或 iframe：取露在视口里面积最大、且中心点没被别的东西挡住的那个
  let best = null;
  for (const el of document.querySelectorAll('body *')) {
    const frame = el.tagName === 'IFRAME' || el.tagName === 'FRAME';
    if (!frame && !(canScroll(el) && /(auto|scroll|overlay)/.test(getComputedStyle(el).overflowY))) continue;
    const r = el.getBoundingClientRect();
    const l = Math.max(r.left, 0), t = Math.max(r.top, 0), rr = Math.min(r.right, W), b = Math.min(r.bottom, H);
    if (rr - l < 50 || b - t < 50) continue;
    const x = (l + rr) / 2, y = (t + b) / 2, area = (rr - l) * (b - t);
    const hit = document.elementFromPoint(x, y);
    if (hit && hit !== el && !el.contains(hit)) continue;
    if (!best || area > best.area) best = { x, y, area, view: b - t, where: frame ? '内嵌框架' : '内部容器', hidden };
  }
  return best || { x: W / 2, y: H / 2, view: H, where: null, hidden };
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const withTimeout = (p, ms) => Promise.race([p, new Promise((_, no) => setTimeout(() => no(new Error('超时')), ms))]);

// 通过 chrome.debugger 发浏览器级鼠标事件，网页收到的是 isTrusted 的真实事件。
// 后台/最小化的标签页不渲染，滚轮事件会一直卡着不返回，所以那时只发鼠标移动。
// 返回 'wheel'（发了滚轮）或 'move'（只发了鼠标移动）；连不上 debugger 时抛错。
async function realInput(tabId, spot, dir, px) {
  const target = { tabId };
  await chrome.debugger.attach(target, '1.3');
  const send = (p) => withTimeout(chrome.debugger.sendCommand(target, 'Input.dispatchMouseEvent', p), 2000);
  try {
    await send({ type: 'mouseMoved', x: spot.x - 8, y: spot.y });
    await send({ type: 'mouseMoved', x: spot.x, y: spot.y });
    if (spot.hidden || !spot.where) return 'move';
    let left = px > 0 ? px : Math.round(spot.view * 0.8);
    while (left > 0) {
      const d = Math.min(100, left); // 一格滚轮约 100 像素
      await send({ type: 'mouseWheel', x: spot.x, y: spot.y, deltaX: 0, deltaY: dir * d });
      left -= d;
      await sleep(40);
    }
    return 'wheel';
  } finally {
    await chrome.debugger.detach(target).catch(() => {});
  }
}

async function setBadge(tabId, on) {
  try {
    await chrome.action.setBadgeText({ tabId, text: on ? 'ON' : '' });
    if (on) await chrome.action.setBadgeBackgroundColor({ tabId, color: '#34c759' });
  } catch { /* 标签页已关闭 */ }
}

async function start(tabId, minutes, px) {
  // 先试注入一次，chrome:// 页、应用商店等页面会直接失败
  await chrome.scripting.executeScript({ target: { tabId }, func: () => true });
  const jobs = await getJobs();
  jobs[tabId] = { minutes, px, dir: 1, count: 0 };
  await setJobs(jobs);
  await chrome.alarms.create(PREFIX + tabId, { delayInMinutes: minutes, periodInMinutes: minutes });
  await setBadge(tabId, true);
}

async function stop(tabId) {
  const jobs = await getJobs();
  delete jobs[tabId];
  await setJobs(jobs);
  await chrome.alarms.clear(PREFIX + tabId);
  await setBadge(tabId, false);
}

// 翻一次并切换下次方向
async function step(tabId) {
  const jobs = await getJobs();
  const job = jobs[tabId];
  if (!job) return { ok: false };

  const [{ result: spot }] = await chrome.scripting.executeScript({ target: { tabId }, func: locate });
  let input = null;
  try {
    input = await realInput(tabId, spot, job.dir, job.px);
  } catch (e) {
    console.warn('真实鼠标事件失败，改用页面滚动', tabId, e);
  }

  let result;
  if (input === 'wheel') {
    result = { ok: true, where: spot.where, mode: '真实滚轮' };
  } else {
    const [res] = await chrome.scripting.executeScript({ target: { tabId }, func: scrollPage, args: [job.dir, job.px] });
    result = {
      ...(res?.result || { ok: false }),
      mode: input === 'move' ? '标签页在后台：真实鼠标移动 + 页面滚动' : '页面滚动',
    };
  }

  job.dir = -job.dir;
  job.count += 1;
  job.last = Date.now();
  job.mode = result.mode;
  await setJobs(jobs);
  await setBadge(tabId, true);
  return result;
}

async function status(tabId) {
  const job = (await getJobs())[tabId];
  if (!job) return { running: false };
  const alarm = await chrome.alarms.get(PREFIX + tabId);
  return { running: true, ...job, next: alarm?.scheduledTime };
}

chrome.alarms.onAlarm.addListener(async (alarm) => {
  if (!alarm.name.startsWith(PREFIX)) return;
  const tabId = Number(alarm.name.slice(PREFIX.length));
  try {
    await step(tabId);
  } catch (e) {
    // 标签页没了就停；其他错误（比如正在加载）等下一轮
    try { await chrome.tabs.get(tabId); } catch { await stop(tabId); }
    console.warn('翻页失败', tabId, e);
  }
});

chrome.tabs.onRemoved.addListener((tabId) => { stop(tabId); });

// 页面跳转后 Chrome 会清掉标签页角标，重新点亮
chrome.tabs.onUpdated.addListener(async (tabId, info) => {
  if (info.status === 'complete' && (await getJobs())[tabId]) setBadge(tabId, true);
});

// 浏览器重启后标签页 ID 全变了，旧任务作废
chrome.runtime.onStartup.addListener(async () => {
  await chrome.alarms.clearAll();
  await setJobs({});
});

chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  const run = {
    start: () => start(msg.tabId, msg.minutes, msg.px),
    stop: () => stop(msg.tabId),
    step: () => step(msg.tabId),
    status: () => status(msg.tabId),
  }[msg.type];
  if (!run) return false;
  run().then((data) => reply({ ok: true, data }), (e) => reply({ ok: false, error: String(e.message || e) }));
  return true;
});
