'use strict';
//By leewheel 20261202 修复 bug_160：启动器补上语言模型（CoA Mind）设置
// 玩家反馈：「启动器没有语言模型的选项，只有仪表盘那可以选」。
// 核查：这些设置项叫 AiPlayerbot.CoaMind.*，本来就写在 modules\playerbots.conf 里，
// 由 mod-playerbots 自带的 CoA Mind 功能读取，不需要额外装 mod-bot-minds。
// 仪表盘有这一页，启动器一直没有，玩家只有开面板才能改。
// 这里补一个和拍卖行机器人设置同构的小模块，只读写下面这几项玩家真正用得上的键，
// 其余键（Group / Channels / Hold / Actions / Events 等行为开关）一律不动。
//End By leewheel

//By leewheel 20261202 只写这几个键：开不开、连哪、用哪个模型、显存多久释放、等多久
const KEYS = {
  enable: 'AiPlayerbot.CoaMind.Enable',
  url: 'AiPlayerbot.CoaMind.Url',
  model: 'AiPlayerbot.CoaMind.Model',
  keepAlive: 'AiPlayerbot.CoaMind.KeepAliveMinutes',
  timeout: 'AiPlayerbot.CoaMind.TimeoutMs',
};

// 默认值取自 mod-playerbots 的 playerbots.conf.dist，玩家没写过时按这个显示
const DEFAULTS = {
  enable: false,
  url: 'http://127.0.0.1:11434',
  model: 'gemma3n:e4b',
  keepAlive: 10,
  timeout: 6000,
};

const confValue = (text, key) =>
  new RegExp(`^[ \\t]*${key.replace(/\./g, '\\.')}[ \\t]*=[ \\t]*"?([^"\\r\\n#]*)"?`, 'm').exec(text || '')?.[1]?.trim();

const bool = value => /^(1|true)$/i.test(String(value ?? '').replace(/"/g, '').trim());

//By leewheel 20261202 从 playerbots.conf 文本读出当前值（缺的项用默认值）
function read(text) {
  const get = key => confValue(text, key);
  const enable = get(KEYS.enable);
  const keepAlive = Number(String(get(KEYS.keepAlive) ?? '').replace(/"/g, '').trim());
  const timeout = Number(String(get(KEYS.timeout) ?? '').replace(/"/g, '').trim());
  return {
    enable: enable == null ? DEFAULTS.enable : bool(enable),
    url: get(KEYS.url) || DEFAULTS.url,
    model: get(KEYS.model) || DEFAULTS.model,
    keepAlive: Number.isFinite(keepAlive) && keepAlive >= 1 ? Math.min(60, Math.round(keepAlive)) : DEFAULTS.keepAlive,
    timeout: Number.isFinite(timeout) && timeout >= 1000 ? Math.min(30000, Math.round(timeout)) : DEFAULTS.timeout,
  };
}

//By leewheel 20261202 校验玩家填的值：地址必须是 http（模块不支持 https），其余做范围收敛
function checked(values) {
  const out = {};
  if (typeof values?.enable === 'boolean') out.enable = values.enable;
  if (typeof values?.url === 'string') {
    const url = values.url.trim();
    if (url && !/^http:\/\//i.test(url)) throw new Error('语言模型地址必须以 http:// 开头（该功能不支持 https）。');
    out.url = url || DEFAULTS.url;
  }
  if (typeof values?.model === 'string') out.model = values.model.trim();
  if (values?.keepAlive !== undefined) {
    const n = Math.round(Number(values.keepAlive));
    if (!Number.isFinite(n)) throw new Error('释放显卡的时间必须是数字（1 到 60 分钟）。');
    out.keepAlive = Math.min(60, Math.max(1, n));
  }
  if (values?.timeout !== undefined) {
    const n = Math.round(Number(values.timeout));
    if (!Number.isFinite(n)) throw new Error('最长等待时间必须是数字（1000 到 30000 毫秒）。');
    out.timeout = Math.min(30000, Math.max(1000, n));
  }
  return out;
}

//By leewheel 20261202 把选择转成要写进 playerbots.conf 的键值对
function keys(values) {
  const out = {};
  if (typeof values?.enable === 'boolean') out[KEYS.enable] = values.enable ? '1' : '0';
  if (typeof values?.url === 'string') out[KEYS.url] = `"${values.url}"`;
  if (typeof values?.model === 'string') out[KEYS.model] = `"${values.model}"`;
  if (values?.keepAlive !== undefined) out[KEYS.keepAlive] = String(values.keepAlive);
  if (values?.timeout !== undefined) out[KEYS.timeout] = String(values.timeout);
  return out;
}

const ALL_KEYS = Object.values(KEYS);

module.exports = { read, checked, keys, ALL_KEYS, DEFAULTS, KEYS };
