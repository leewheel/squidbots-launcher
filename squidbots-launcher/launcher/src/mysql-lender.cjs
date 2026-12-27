'use strict';
// MySQL lent to a realm task (switch on, new bots, switch off) on a stopped server: started for the task and stopped
// again when the last such task ends, success or failure, so the home page never shows a server half started that
// the player did not start. Kept running when it already ran, or when a world, the authserver or a realm runs.
function mysqlLender({ status, start, stopAll, realmRunning }) {
  let tasks = 0;
  let stopAfter = false;
  return async function withMysql(work) {
    if (tasks === 0) stopAfter = !(await status()).some(service => service.id === 'mysql' && service.state === 'running');
    tasks++;
    try {
      await start('mysql');
      return await work();
    } finally {
      tasks--;
      if (tasks === 0 && stopAfter) {
        const now = await status();
        //By leewheel 20261211 采纳上游 87c3653：MySQL 从未启动时不该做整套停止。
        //  实弹：「谁能加入」在「仅此电脑」下保存，MySQL 根本没起过，旧逻辑仍走 stopAll，
        //  白白等 8 秒。只有 MySQL 真在运行时才需要收拾（别的国度/世界还在跑时也不动）。
        const mysql = now.some(service => service.id === 'mysql' && ['running', 'starting'].includes(service.state));
        const others = now.some(service => service.id !== 'mysql' && ['running', 'starting'].includes(service.state));
        if (mysql && !others && !(await realmRunning().catch(() => false))) await stopAll().catch(() => {});
        //End By leewheel
      }
    }
  };
}

module.exports = { mysqlLender };
