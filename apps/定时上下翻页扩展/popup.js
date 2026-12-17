const $ = (id) => document.getElementById(id);
let tabId;

const send = (type, extra = {}) => chrome.runtime.sendMessage({ type, tabId, ...extra });
const time = (ms) => new Date(ms).toLocaleTimeString('zh-CN', { hour12: false });

async function render() {
  const res = await send('status');
  const s = res.data;
  const state = $('state');
  if (s.running) {
    state.className = 'on';
    state.textContent = `运行中：每 ${s.minutes} 分钟一次，已翻 ${s.count} 次\n`
      + `下次 ${time(s.next)} 向${s.dir > 0 ? '下' : '上'}`
      + (s.mode ? `\n上次：${s.mode}` : '');
    state.style.whiteSpace = 'pre-line';
    $('minutes').value = s.minutes;
    $('px').value = s.px;
    $('toggle').textContent = '停止';
    $('toggle').className = 'stop';
  } else {
    state.className = '';
    state.textContent = '当前标签页未开启';
    $('toggle').textContent = '开始';
    $('toggle').className = '';
  }
  $('minutes').disabled = $('px').disabled = s.running;
  $('now').disabled = !s.running;
  $('now').style.opacity = s.running ? 1 : 0.4;
}

$('toggle').onclick = async () => {
  const running = $('toggle').className === 'stop';
  let res;
  if (running) {
    res = await send('stop');
  } else {
    const minutes = Math.max(0.5, Number($('minutes').value) || 3);
    const px = Math.max(0, Math.round(Number($('px').value) || 0));
    res = await send('start', { minutes, px });
  }
  $('msg').textContent = res.ok ? '' : `这个页面不能用：${res.error}`;
  render();
};

$('now').onclick = async () => {
  const res = await send('step');
  $('msg').textContent = res.ok && res.data.ok
    ? `已翻动（${res.data.where}，${res.data.mode}）`
    : `没找到可滚动的区域${res.error ? '：' + res.error : ''}`;
  render();
};

chrome.tabs.query({ active: true, currentWindow: true }).then(([tab]) => {
  tabId = tab.id;
  render();
});
