'use strict';
//By leewheel 20261212 回归：登录服自己在跑时，检查页不能再报「3724 被系统留走/被占用」。
// 现场：2026-12-12 老大反馈「启动器一直误报 3724 被占用」。老实现只做一次 canBind，
// 而登录服正常运行时 3724 正是被它自己监听着，绑定必然失败 → 每次检查都飘红，还引导去提权。
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const net = require('node:net');
const doctor = require('../src/port-doctor.cjs');

function makeRoot() {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'coa-port-doctor-'));
  fs.mkdirSync(path.join(root, '.state'), { recursive: true });
  fs.writeFileSync(path.join(root, 'authserver.exe'), '');
  return root;
}

function listen() {
  return new Promise(resolve => {
    const server = net.createServer(() => {});
    server.listen(0, '127.0.0.1', () => resolve({ server, port: server.address().port }));
  });
}

test('登录服自己监听着端口时：算 serving，不报占用，也不给修复按钮', async () => {
  const root = makeRoot();
  const { server, port } = await listen();
  try {
    fs.writeFileSync(path.join(root, '.state', 'auth.json'),
      JSON.stringify({ pid: process.pid, exe: path.join(root, 'authserver.exe') }));
    const [row] = await doctor.diagnose([port], { root });
    assert.equal(row.pid, process.pid, '必须认出监听者 PID');
    assert.equal(row.serving, true, '自家登录服占着端口是正常服务');
    assert.equal(row.blocked, false, '不能报占用');
  } finally {
    server.close();
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test('外来程序占着端口：仍然报占用（不能把真冲突藏起来）', async () => {
  const root = makeRoot();
  const { server, port } = await listen();
  try {
    // 没有 .state 记录，监听者是本测试进程的 node，路径不在 root 下
    const [row] = await doctor.diagnose([port], { root });
    assert.equal(row.serving, false);
    assert.equal(row.blocked, true, '别人的程序占着就要报出来');
    assert.equal(row.code, 'EADDRINUSE');
  } finally {
    server.close();
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test('没人监听且能绑：判为可用，不报占用', async () => {
  const root = makeRoot();
  const { server, port } = await listen();
  await new Promise(done => server.close(done));
  try {
    const [row] = await doctor.diagnose([port], { root });
    assert.equal(row.blocked, false);
    assert.equal(row.bindable, true);
    assert.equal(row.serving, false);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test('不带 root 时退回旧口径：有监听就算占用（避免调用方漏传后静默放过）', async () => {
  const { server, port } = await listen();
  try {
    const [row] = await doctor.diagnose([port]);
    assert.equal(row.serving, false);
    assert.equal(row.blocked, true);
  } finally {
    server.close();
  }
});
