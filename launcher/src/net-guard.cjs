'use strict';
// Electron's net.fetch builds its Response inside an event handler: an answer whose HTTP status is outside 200-599
// (0, 600, 999… sent by some proxies, antivirus filters or captive portals) throws there, out of every try/catch.
// The player saw « A JavaScript error occurred in the main process: init["status"] must be in the range of 200 to 599 »
// and the request never settled. Two guards:
//  - guardSession: such a status is read as 502 Bad Gateway before Electron sees it, and logged with its address;
//  - guardProcess: whatever still escapes is logged; only this known network case skips the error box.

// 1xx is handled by Chromium itself (101 is a WebSocket upgrade); a Response only takes 200-599.
const badStatus = code => !Number.isInteger(code) || code < 100 || code > 599 || (code < 200 && code !== 101);

//By leewheel 2026年12月2日 本机面板要嵌进启动器窗口（iframe），得先把「禁止被别的页面嵌」的响应头摘掉。
// 机器人仪表盘是 playerbots 那边起的 python 本地服务，它自己不带这些头（已确认），但同样跑在本机的
// 其它服务（面板的静态资源、将来换的版本）可能会加。只对本机回环地址动手：
//  - X-Frame-Options：DENY/SAMEORIGIN 会让 iframe 整块空白；
//  - Content-Security-Policy 里的 frame-ancestors：只要写了就不许嵌，要么整条删，要么把那条指令摘掉。
// 绝不碰外网响应：那是别人的站点，改它的安全头没有正当性。
const LOOPBACK = /^https?:\/\/(?:localhost|127\.0\.0\.1|\[::1\])(?::\d+)?(?:\/|$)/i;
function stripEmbedBlockers(headers) {
  for (const key of Object.keys(headers || {})) {
    const name = key.toLowerCase();
    if (name === 'x-frame-options') { delete headers[key]; continue; }
    if (name !== 'content-security-policy') continue;
    // 按 ; 拆成一条条指令，丢掉 frame-ancestors 那条，其余原样拼回去。
    // 不能用「整串正则替换」：指令可能出现在句首（前面没有分号），也可能带换行，边界很容易漏，
    // 而漏掉的后果就是 iframe 依旧空白 —— 这种错静默、难查，所以拆开逐条判最稳。
    const kept = [].concat(headers[key])
      .map(policy => String(policy).split(';')
        .map(part => part.trim())
        .filter(part => part && !/^frame-ancestors\b/i.test(part))
        .join('; '))
      .filter(policy => policy.trim() !== '');
    if (kept.length) headers[key] = kept; else delete headers[key];
  }
  return headers;
}

function guardSession(session, log = () => {}) {
  session.webRequest.onHeadersReceived((details, callback) => {
    //By leewheel 2026年12月2日 本机回环地址：摘掉禁止嵌入的头（面板 iframe 要用）
    const headers = LOOPBACK.test(String(details.url || ''))
      ? stripEmbedBlockers(details.responseHeaders)
      : details.responseHeaders;
    if (!badStatus(details.statusCode)) return callback({ responseHeaders: headers });
    log(`net: ${String(details.url).slice(0, 300)} answered HTTP ${details.statusCode} (${String(details.statusLine || '').slice(0, 80)}), read as 502`);
    callback({ statusLine: 'HTTP/1.1 502 Bad Gateway', responseHeaders: headers });
  });
}

const isNetStatusError = error => error instanceof RangeError && /init\["status"\] must be in the range of 200 to 599/.test(String(error.message));

function guardProcess(proc, { log = () => {}, showErrorBox = () => {} } = {}) {
  proc.on('uncaughtException', error => {
    const stack = String(error && (error.stack || error.message) || error);
    log(`uncaught exception: ${stack}`);
    if (isNetStatusError(error)) return;
    // Every other failure keeps the box Electron shows by default: nothing real is hidden.
    showErrorBox('A JavaScript error occurred in the main process', `Uncaught Exception:\n${stack}`);
  });
  proc.on('unhandledRejection', reason => log(`unhandled rejection: ${String(reason && (reason.stack || reason.message) || reason)}`));
}

module.exports = { badStatus, stripEmbedBlockers, guardSession, guardProcess, isNetStatusError };
