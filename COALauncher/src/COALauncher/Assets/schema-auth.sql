# By leewheel 2026年11月6日 启动器自带建表脚本（pending_db_auth，只含 CREATE TABLE IF NOT EXISTS，可重复执行）。
# 用途：核心的数据库自动更新被关闭（Updates.EnableDatabases = 0），新版本新增的表由启动器兜底创建，
# 否则世界服在 mysql_stmt_prepare 阶段会报 “Table ... doesn't exist” 并退出。
# End By leewheel
SET NAMES utf8mb4;
CREATE TABLE IF NOT EXISTS `raf_accounts` (
  `account_id` INT UNSIGNED NOT NULL,
  `started_at` BIGINT UNSIGNED NOT NULL,
  `validated_at` BIGINT UNSIGNED DEFAULT NULL,
  PRIMARY KEY (`account_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS `raf_progress` (
  `account_id` INT UNSIGNED NOT NULL,
  `realm_id` INT UNSIGNED NOT NULL,
  `guid` INT UNSIGNED NOT NULL,
  `baseline_time` BIGINT UNSIGNED NOT NULL,
  `played_time` BIGINT UNSIGNED NOT NULL,
  `session_token` BIGINT UNSIGNED NOT NULL,
  `qualified_seconds` INT UNSIGNED NOT NULL DEFAULT 0,
  PRIMARY KEY (`account_id`, `realm_id`, `guid`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS `raf_claims` (
  `claim_id` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  `account_id` INT UNSIGNED NOT NULL,
  `reward_id` INT UNSIGNED NOT NULL,
  `realm_id` INT UNSIGNED NOT NULL,
  `guid` INT UNSIGNED NOT NULL,
  `item_id` INT UNSIGNED NOT NULL,
  `quantity` INT UNSIGNED NOT NULL,
  `created_at` BIGINT UNSIGNED NOT NULL,
  `delivered_at` BIGINT UNSIGNED DEFAULT NULL,
  PRIMARY KEY (`claim_id`),
  UNIQUE KEY `account_reward` (`account_id`, `reward_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS `raf_link_lock` (
  `id` TINYINT UNSIGNED NOT NULL,
  `generation` BIGINT UNSIGNED NOT NULL DEFAULT 0,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS `raf_recruit_claims` (
  `claim_id` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  `account_id` INT UNSIGNED NOT NULL,
  `reward_id` INT UNSIGNED NOT NULL,
  `realm_id` INT UNSIGNED NOT NULL,
  `guid` INT UNSIGNED NOT NULL,
  `item_id` INT UNSIGNED NOT NULL,
  `quantity` INT UNSIGNED NOT NULL,
  `created_at` BIGINT UNSIGNED NOT NULL,
  `delivered_at` BIGINT UNSIGNED DEFAULT NULL,
  PRIMARY KEY (`claim_id`),
  UNIQUE KEY `account_realm_reward` (`account_id`, `realm_id`, `reward_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- By leewheel 20261224 补齐核心近期新增的登录库表（均来自核心原始建表语句）
CREATE TABLE IF NOT EXISTS `account_hwid_session` (
  `account_id` INT UNSIGNED NOT NULL,
  `login_time` INT UNSIGNED NOT NULL,
  `hashes`     VARBINARY(264) NOT NULL COMMENT '数量 x {类型, 32 字节哈希}；空表示客户端没上报',
  PRIMARY KEY (`account_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='最近一次认证服务器登录时上报的硬件码';

CREATE TABLE IF NOT EXISTS `coa_ptr_copy_request` (
  `id` INT UNSIGNED NOT NULL AUTO_INCREMENT,
  `account` INT UNSIGNED NOT NULL,
  `source_realm` INT UNSIGNED NOT NULL,
  `source_guid` INT UNSIGNED NOT NULL,
  `source_name` VARCHAR(12) NOT NULL,
  `target_realm` INT UNSIGNED NOT NULL,
  `dump` LONGTEXT DEFAULT NULL,
  `requested_at` INT UNSIGNED NOT NULL,
  `state` TINYINT UNSIGNED NOT NULL DEFAULT 0,
  `result` VARCHAR(255) NOT NULL DEFAULT '',
  `copy_guid` INT UNSIGNED NOT NULL DEFAULT 0,
  `copy_name` VARCHAR(12) NOT NULL DEFAULT '',
  `completed_at` INT UNSIGNED NOT NULL DEFAULT 0,
  `notified` TINYINT UNSIGNED NOT NULL DEFAULT 0,
  PRIMARY KEY (`id`),
  KEY `target_state` (`target_realm`, `state`),
  KEY `source_character` (`source_realm`, `source_guid`),
  KEY `source_notified` (`source_realm`, `notified`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS `account_hwid` (
  `account_id` INT UNSIGNED NOT NULL,
  `kind`       TINYINT UNSIGNED NOT NULL,
  `hash`       BINARY(32) NOT NULL,
  `first_seen` INT UNSIGNED NOT NULL,
  `last_seen`  INT UNSIGNED NOT NULL,
  PRIMARY KEY (`account_id`, `kind`, `hash`),
  KEY `idx_hash` (`hash`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='每个账号见过的硬件码';

CREATE TABLE IF NOT EXISTS `hwid_banned` (
  `kind`       TINYINT UNSIGNED NOT NULL,
  `hash`       BINARY(32) NOT NULL,
  `account_id` INT UNSIGNED NOT NULL COMMENT '发起封禁的账号',
  `bandate`    INT UNSIGNED NOT NULL,
  `unbandate`  INT UNSIGNED NOT NULL COMMENT '与 bandate 相同表示永久封禁，与 account_banned 一致',
  `bannedby`   VARCHAR(50) NOT NULL,
  `banreason`  VARCHAR(255) NOT NULL,
  `active`     TINYINT UNSIGNED NOT NULL DEFAULT 1,
  PRIMARY KEY (`kind`, `hash`, `account_id`, `bandate`),
  KEY `idx_hash` (`hash`),
  KEY `idx_account` (`account_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci COMMENT='已封禁的硬件码';
-- End By leewheel
