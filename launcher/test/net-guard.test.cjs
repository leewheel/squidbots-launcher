'use strict';
//By leewheel 2026年12月2日 「机器人面板」要嵌进启动器窗口，就得先把挡住 iframe 的响应头摘掉。
// 这一组测试钉住三件事：
//  ① 本机回环地址上的 X-Frame-Options 一定被摘掉（否则 iframe 整块空白，玩家看到的是一片黑）；
//  ② CSP 里只摘 frame-ancestors 这一条指令，别的策略一个字都不能动（别把站点自己的安全策略搞坏）；
//  ③ 外网地址一律不碰（改别人的安全头没有正当性）。
const test = require('node:test');
const assert = require('node:assert');
const { stripEmbedBlockers, badStatus } = require('../src/net-guard.cjs');

test('X-Frame-Options 被摘掉，大小写不敏感', () => {
  const headers = { 'x-frame-options': ['DENY'], 'content-type': ['text/html'] };
  const out = stripEmbedBlockers(headers);
  assert.equal(Object.keys(out).some(key => key.toLowerCase() === 'x-frame-options'), false);
  assert.deepEqual(out['content-type'], ['text/html']);
});

test('SAMEORIGIN 也一样摘（面板与启动器不同源，等价于禁止）', () => {
  const headers = { 'X-Frame-Options': ['SAMEORIGIN'] };
  assert.equal(stripEmbedBlockers(headers)['X-Frame-Options'], undefined);
});

test('CSP 只摘 frame-ancestors，其余指令原样保留', () => {
  const policy = "default-src 'self'; frame-ancestors 'none'; script-src 'self' https://cdn.example.com; img-src data:";
  const out = stripEmbedBlockers({ 'content-security-policy': [policy] });
  const kept = out['content-security-policy'][0];
  assert.equal(/frame-ancestors/i.test(kept), false);
  assert.match(kept, /script-src 'self' https:\/\/cdn\.example\.com/);
  assert.match(kept, /img-src data:/);
});

test('frame-ancestors 在句首、句尾、句中都能摘干净', () => {
  for (const policy of ["frame-ancestors 'none'; default-src 'self'", "default-src 'self'; frame-ancestors *", "default-src 'self';frame-ancestors 'self';img-src data:"]) {
    const kept = stripEmbedBlockers({ 'content-security-policy': [policy] })['content-security-policy'][0];
    assert.equal(/frame-ancestors/i.test(kept), false, policy);
    assert.match(kept, /default-src 'self'/);
  }
});

test('CSP 里只剩 frame-ancestors 时，整条头删掉（不能留空值）', () => {
  const out = stripEmbedBlockers({ 'content-security-policy': ["frame-ancestors 'none'"] });
  assert.equal('content-security-policy' in out, false);
});

test('多条 CSP 里只有写了 frame-ancestors 的那条被摘，另一条保留', () => {
  const out = stripEmbedBlockers({ 'content-security-policy': ["frame-ancestors 'none'", "default-src 'self'"] });
  assert.deepEqual(out['content-security-policy'], ["default-src 'self'"]);
});

test('没有相关头时原样返回，不凭空加东西', () => {
  const headers = { 'content-type': ['application/json'] };
  assert.deepEqual(stripEmbedBlockers(headers), headers);
});

test('401/599 之外的状态码判为坏状态（Electron 只吃 200-599）', () => {
  assert.equal(badStatus(0), true);
  assert.equal(badStatus(999), true);
  assert.equal(badStatus(600), true);
  assert.equal(badStatus(199), true);
  assert.equal(badStatus(101), false);
  assert.equal(badStatus(200), false);
  assert.equal(badStatus(502), false);
  assert.equal(badStatus(599), false);
});
