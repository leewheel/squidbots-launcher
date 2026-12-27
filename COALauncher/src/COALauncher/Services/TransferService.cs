using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261214 角色转服：把某账号在一个国度的角色搬到另一个国度
// 铁律（照抄原版 realm-transfer.cjs）：只转角色个人数据，绝不转公会/好友/组队等社交关系；
// 执行时源与目标国度都必须停止（世界服正在加载角色时改库会弄坏数据）。
public sealed class TransferRealm
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Characters { get; set; } = "";
}

public sealed class TransferCharacter
{
    public int Guid { get; set; }
    public string Name { get; set; } = "";
    public int Level { get; set; }
    public long Money { get; set; }
    public string MoneyText => (Money / 10000.0).ToString("F2");
}

public sealed class TransferGroup
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Available { get; set; }
    public List<TransferCharacter> Characters { get; set; } = new();
    public string CountText => $"{Characters.Count} 个角色";
}

/// <summary>一条表规则（对照核心 PlayerDump.cpp 的 DumpTables[]/BaseTables[] 与 CoAPtrCharacterCopy 注册表）</summary>
public sealed class TransferTable
{
    public string Table { get; set; } = "";
    public string Kind { get; set; } = "";           // char / owner / mail / bank / item / mailitem / pettable
    public string[] GuidCols { get; set; } = Array.Empty<string>();
    public string[] ItemCols { get; set; } = Array.Empty<string>();
    public string[] MailCols { get; set; } = Array.Empty<string>();
    public string[] PetCols { get; set; } = Array.Empty<string>();
    public string[] EqsetCols { get; set; } = Array.Empty<string>();
    public string ItemWhere { get; set; } = "item_guid";
    public string CharFilter { get; set; } = "";
}

public sealed class TransferBackup
{
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
    public long Size { get; set; }
    public DateTime CreatedAt { get; set; }
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Username { get; set; } = "";
    public List<string> CharacterNames { get; set; } = new();
    public string Title => CharacterNames.Count > 0 ? string.Join("、", CharacterNames) : "若干角色";
    public string Route => $"{TransferService.TitleOf(From)} → {TransferService.TitleOf(To)}";
}

//By leewheel 20261214 角色转服服务：离线 SQL 实现，不要求世界服在跑，可多角色、可备份、可恢复
public sealed class TransferService
{
    private readonly RealmService _realms;

    public TransferService(RealmService realms) => _realms = realms;

    public static readonly TransferRealm[] RealmList =
    {
        new() { Key = "coa", Title = "Conquest of Azeroth", Characters = "acore_characters" },
        new() { Key = "wildcard", Title = "Darkmoon (Wildcard)", Characters = "acore_characters_wildcard" },
        new() { Key = "reborn", Title = "WCR", Characters = "acore_characters_reborn" },
        new() { Key = "dawnrise", Title = "Dawnrise (Free Pick)", Characters = "acore_characters_dawnrise" },
        new() { Key = "living", Title = "Malfurion", Characters = "acore_characters_living" },
    };

    public static string TitleOf(string key) => RealmList.FirstOrDefault(r => r.Key == key)?.Title ?? (string.IsNullOrEmpty(key) ? "" : key);
    private static string CharactersDb(string key) => RealmList.FirstOrDefault(r => r.Key == key)?.Characters
        ?? throw new InvalidOperationException($"未知的国度：{key}");

    public string BackupDir => Path.Combine(_realms.Root, "Backups", "transfers");

    // 核心角色个人表（CORE_CHAR_TABLES + COA_CHAR_TABLES），逐条照抄核心源码表清单
    private static readonly string[] CoaCharTables =
    {
        "character_appearance", "character_appearance_outfit", "character_appearance_settings",
        "character_ascension_state", "character_brew_of_the_month", "character_callboard_contract",
        "character_manastorm_completed_depth", "character_manastorm_completion_reward_state",
        "character_manastorm_pending_currency", "character_manastorm_pending_experience",
        "character_manastorm_pending_unlock", "character_manastorm_progress", "character_manastorm_reward_state",
        "character_manastorm_stage_receipt", "character_manastorm_unlock", "character_manastorm_weekly_cache",
        "character_settings", "character_worldforged_loot",
        "ascension_manastorm_bonus", "ascension_manastorm_clear", "ascension_manastorm_loadout",
        "ascension_manastorm_xp", "manastorm_weekly_cache_lockout", "coa_build_creator_active",
        "coa_challenge_completion", "coa_challenge_failure", "coa_character_challenge", "coa_character_condition",
        "coa_character_fatigue", "coa_character_gamemode", "coa_character_gamemode_lives",
        "coa_character_objective", "coa_character_survival", "coa_custom_trial", "coa_custom_trial_active",
        "coa_custom_trial_completion", "coa_custom_trial_entry", "coa_custom_trial_vote", "coa_mystic_enchant",
        "coa_mystic_enchant_known", "coa_mystic_enchant_slot", "coa_mythic_best", "coa_mythic_weekly",
        "mod_craftsmans_codex",
    };

    private static readonly string[] CoreCharTables =
    {
        "character_account_data", "character_achievement", "character_achievement_progress",
        "character_action", "character_aura", "character_declinedname", "character_glyphs",
        "character_homebind", "character_queststatus", "character_queststatus_daily",
        "character_queststatus_weekly", "character_queststatus_monthly", "character_queststatus_seasonal",
        "character_queststatus_rewarded", "character_reputation", "character_skills", "character_spell",
        "character_spell_cooldown", "character_talent",
    };

    private static readonly List<TransferTable> Tables = BuildTables();

    private static List<TransferTable> BuildTables()
    {
        var list = new List<TransferTable>();
        foreach (var t in CoreCharTables.Concat(CoaCharTables))
            list.Add(new TransferTable { Table = t, Kind = "char", GuidCols = new[] { "guid" } });

        list.Add(new TransferTable { Table = "character_inventory", Kind = "char", GuidCols = new[] { "guid" }, ItemCols = new[] { "item", "bag" } });
        list.Add(new TransferTable { Table = "character_pet", Kind = "owner", GuidCols = new[] { "owner" }, PetCols = new[] { "id" } });
        list.Add(new TransferTable { Table = "character_pet_declinedname", Kind = "owner", GuidCols = new[] { "owner" }, PetCols = new[] { "id" } });
        list.Add(new TransferTable { Table = "pet_aura", Kind = "pettable", PetCols = new[] { "guid" } });
        list.Add(new TransferTable { Table = "pet_spell", Kind = "pettable", PetCols = new[] { "guid" } });
        list.Add(new TransferTable { Table = "pet_spell_cooldown", Kind = "pettable", PetCols = new[] { "guid" } });
        list.Add(new TransferTable { Table = "mail", Kind = "mail", GuidCols = new[] { "receiver" }, MailCols = new[] { "id" } });
        list.Add(new TransferTable { Table = "mail_items", Kind = "mailitem", GuidCols = new[] { "receiver" }, ItemCols = new[] { "item_guid" }, MailCols = new[] { "mail_id" } });
        list.Add(new TransferTable { Table = "character_gifts", Kind = "item", GuidCols = new[] { "guid" }, ItemCols = new[] { "item_guid" } });

        var eqCols = Enumerable.Range(0, 19).Select(i => "item" + i).ToArray();
        list.Add(new TransferTable { Table = "character_equipmentsets", Kind = "char", GuidCols = new[] { "guid" }, EqsetCols = new[] { "setguid" }, ItemCols = eqCols });

        list.Add(new TransferTable { Table = "character_item_scaling", Kind = "item", ItemCols = new[] { "item_guid" } });
        list.Add(new TransferTable { Table = "coa_mc_fire_lord_cache_tier", Kind = "item", ItemWhere = "ItemGuid", ItemCols = new[] { "ItemGuid" } });
        list.Add(new TransferTable { Table = "ascension_manastorm_cache", Kind = "item", ItemWhere = "item", ItemCols = new[] { "item" }, GuidCols = new[] { "guid" }, CharFilter = "guid" });
        list.Add(new TransferTable { Table = "coa_character_looted_item", Kind = "item", ItemWhere = "itemGuid", ItemCols = new[] { "itemGuid" }, GuidCols = new[] { "guid" }, CharFilter = "guid" });

        list.Add(new TransferTable { Table = "mod_ascension_bank_tab", Kind = "bank", GuidCols = new[] { "owner_id" } });
        list.Add(new TransferTable { Table = "mod_ascension_bank_money", Kind = "bank", GuidCols = new[] { "owner_id" } });
        list.Add(new TransferTable { Table = "mod_ascension_bank_item", Kind = "bank", GuidCols = new[] { "owner_id" }, ItemCols = new[] { "item_guid" } });
        return list;
    }

    private const string ItemTable = "item_instance";
    private MySqlClient Db => _realms.Db;

    // ---------------------------------------------------------------- 列角色
    public async Task<(string account, int accountId, List<TransferGroup> realms)> ListAccountAsync(string username)
    {
        var login = (username ?? "").Trim().ToUpperInvariant();
        if (login.Length < 2 || login.Length > 20 || !login.All(c => char.IsLetterOrDigit(c) && c < 128))
            throw new InvalidOperationException("账号名不合法（2-20 位字母或数字）。");

        var idText = (await Db.QueryScalarAsync($"SELECT id FROM acore_auth.account WHERE UPPER(username) = '{login}'")).Trim();
        if (!int.TryParse(idText, out var accountId) || accountId <= 0)
            throw new InvalidOperationException($"没有名为 {login} 的账号。");

        var groups = new List<TransferGroup>();
        foreach (var realm in RealmList)
        {
            var exists = (await Db.QueryScalarAsync($"SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{realm.Characters}'")).Trim();
            var group = new TransferGroup { Key = realm.Key, Title = realm.Title };
            if (exists != "0" && exists.Length > 0)
            {
                group.Available = true;
                var rows = await Db.QueryRowsAsync(
                    $"SELECT guid, name, level, IFNULL(money,0) FROM {realm.Characters}.characters WHERE account = {accountId} ORDER BY level DESC, name");
                foreach (var row in rows.Where(r => r.Count >= 4))
                {
                    group.Characters.Add(new TransferCharacter
                    {
                        Guid = int.TryParse(row[0], out var g) ? g : 0,
                        Name = row[1],
                        Level = int.TryParse(row[2], out var lv) ? lv : 0,
                        Money = long.TryParse(row[3], out var m) ? m : 0,
                    });
                }
            }
            groups.Add(group);
        }
        return (login, accountId, groups);
    }

    // ---------------------------------------------------------------- 转服
    public async Task<(List<string> moved, TransferBackup backup)> RunAsync(string username, string from, string to, IEnumerable<int> guids, Action<string> notify)
    {
        var login = (username ?? "").Trim().ToUpperInvariant();
        if (RealmList.All(r => r.Key != from) || RealmList.All(r => r.Key != to))
            throw new InvalidOperationException("国度不合法。");
        if (from == to) throw new InvalidOperationException("来源国度与目标国度不能相同。");
        var srcDb = CharactersDb(from);
        var dstDb = CharactersDb(to);
        var want = (guids ?? Enumerable.Empty<int>()).Distinct().Where(g => g > 0).ToList();
        if (want.Count == 0) throw new InvalidOperationException("请至少选择一个要转服的角色。");
        if (want.Count > 10) throw new InvalidOperationException("一次最多转 10 个角色。");

        var idText = (await Db.QueryScalarAsync($"SELECT id FROM acore_auth.account WHERE UPPER(username) = '{login}'")).Trim();
        if (!int.TryParse(idText, out var accountId) || accountId <= 0)
            throw new InvalidOperationException($"没有名为 {login} 的账号。");

        var dstExists = (await Db.QueryScalarAsync($"SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{dstDb}'")).Trim();
        if (dstExists == "0" || dstExists.Length == 0)
            throw new InvalidOperationException("目标国度还没建立：请先在「国度」页里把它打开。");

        var picked = new List<TransferCharacter>();
        foreach (var guid in want)
        {
            var name = (await Db.QueryScalarAsync($"SELECT name FROM {srcDb}.characters WHERE guid = {guid} AND account = {accountId}")).Trim();
            if (name.Length == 0) throw new InvalidOperationException($"角色 {guid} 不属于账号 {login}，或已不存在。");
            picked.Add(new TransferCharacter { Guid = guid, Name = name });
        }

        var clashes = new List<string>();
        foreach (var item in picked)
        {
            var exist = (await Db.QueryScalarAsync($"SELECT guid FROM {dstDb}.characters WHERE name = '{item.Name.Replace("'", "''")}'")).Trim();
            if (exist.Length > 0) clashes.Add(item.Name);
        }
        if (clashes.Count > 0)
            throw new InvalidOperationException($"目标国度已有同名角色：{string.Join("、", clashes)}。请先在目标国度改名或删除同名角色。");

        Directory.CreateDirectory(BackupDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var fileName = $"transfer-{from}-to-{to}-{stamp}.sql";
        var backupFile = Path.Combine(BackupDir, fileName);
        notify?.Invoke($"正在备份 {picked.Count} 个源角色…");
        await BackupAsync(srcDb, accountId, picked, backupFile);

        var done = new List<(int newGuid, Dictionary<int, int> items, Dictionary<int, int> mails, Dictionary<int, int> pets)>();
        try
        {
            foreach (var item in picked)
            {
                notify?.Invoke($"正在搬运「{item.Name}」…");
                var moved = await MoveOneAsync(srcDb, dstDb, accountId, item.Guid);
                done.Add(moved);
            }
        }
        catch
        {
            foreach (var item in done)
            {
                try { await RollbackAsync(dstDb, item.newGuid, item.items.Values, item.mails.Values, item.pets.Values); } catch { }
            }
            throw;
        }

        var meta = new TransferBackup
        {
            Name = fileName,
            File = backupFile,
            Size = File.Exists(backupFile) ? new FileInfo(backupFile).Length : 0,
            CreatedAt = DateTime.Now,
            From = from,
            To = to,
            Username = login,
            CharacterNames = picked.Select(p => p.Name).ToList(),
        };
        File.WriteAllText(Path.ChangeExtension(backupFile, ".json"), JsonUtil.Serialize(meta), new UTF8Encoding(false));
        notify?.Invoke($"转服完成：{picked.Count} 个角色已到 {TitleOf(to)}。");
        return (picked.Select(p => p.Name).ToList(), meta);
    }

    private async Task<(int newGuid, Dictionary<int, int> items, Dictionary<int, int> mails, Dictionary<int, int> pets)> MoveOneAsync(
        string srcDb, string dstDb, int accountId, int oldGuid)
    {
        var charGuid = await NextFreeAsync(dstDb, "characters", "guid");
        var itemBase = await NextFreeAsync(dstDb, ItemTable, "guid");
        var mailBase = await NextFreeAsync(dstDb, "mail", "id");
        var petBase = await NextFreeAsync(dstDb, "character_pet", "id");
        var eqBase = await NextFreeAsync(dstDb, "character_equipmentsets", "setguid");

        var items = await MapOfAsync($"SELECT guid FROM {srcDb}.{ItemTable} WHERE owner_guid = {oldGuid} ORDER BY guid", itemBase);
        var mails = await MapOfAsync($"SELECT id FROM {srcDb}.mail WHERE receiver = {oldGuid} ORDER BY id", mailBase);
        var pets = await MapOfAsync($"SELECT id FROM {srcDb}.character_pet WHERE owner = {oldGuid} ORDER BY id", petBase);
        var eqsets = await MapOfAsync($"SELECT setguid FROM {srcDb}.character_equipmentsets WHERE guid = {oldGuid} ORDER BY setguid", eqBase);

        var dstCols = await ColumnsOfAsync(dstDb);
        var srcCols = await ColumnsOfAsync(srcDb);

        // ① 角色本体
        var body = BuildInsert(new Ctx { CharGuid = charGuid, AccountId = accountId, OldGuid = oldGuid, Items = items, Mails = mails, Pets = pets, Eqsets = eqsets, SrcDb = srcDb, DstDb = dstDb },
            new TransferTable { Table = "characters", Kind = "char", GuidCols = new[] { "guid" } }, dstCols, srcCols);
        if (body != null) await Db.ExecAsync(body);

        // ② 物品主表：主键换新编号，owner_guid 换新角色 guid（核心 GUID_TYPE_CHAR）
        var itemSql = BuildInsertItems(new Ctx { CharGuid = charGuid, Items = items, SrcDb = srcDb, DstDb = dstDb }, dstCols, srcCols);
        if (itemSql != null) await Db.ExecAsync(itemSql);

        // ③ 其余个人表
        var ctx = new Ctx { CharGuid = charGuid, AccountId = accountId, OldGuid = oldGuid, Items = items, Mails = mails, Pets = pets, Eqsets = eqsets, SrcDb = srcDb, DstDb = dstDb };
        foreach (var rule in Tables)
        {
            if (rule.Table == "characters" || rule.Table == ItemTable) continue;
            var sql = BuildInsert(ctx, rule, dstCols, srcCols);
            if (sql != null) await Db.ExecAsync(sql);
        }

        // ④ 删源行（社交/公会表不在清单里，保持原样）
        var deletes = DeleteStatements(srcDb, oldGuid, items.Keys, mails.Keys, pets.Keys);
        await ExecChunksAsync(deletes);
        return (charGuid, items, mails, pets);
    }

    private sealed class Ctx
    {
        public int CharGuid;
        public int AccountId;
        public int OldGuid;
        public Dictionary<int, int> Items = new();
        public Dictionary<int, int> Mails = new();
        public Dictionary<int, int> Pets = new();
        public Dictionary<int, int> Eqsets = new();
        public string SrcDb = "";
        public string DstDb = "";
    }

    private static string BuildInsertItems(Ctx ctx, Dictionary<string, List<string>> dstCols, Dictionary<string, List<string>> srcCols)
    {
        if (!dstCols.TryGetValue(ItemTable, out var dst) || !srcCols.TryGetValue(ItemTable, out var src) || ctx.Items.Count == 0) return null;
        var columns = dst.Where(c => src.Contains(c)).ToList();
        if (columns.Count == 0) return null;
        var select = columns.Select(column =>
        {
            var low = column.ToLowerInvariant();
            if (low == "guid") return CaseMap(column, ctx.Items);
            if (low == "owner_guid") return ctx.CharGuid.ToString();
            return $"`{column}`";
        });
        var list = string.Join(",", ctx.Items.Keys);
        return "SET @OLD_SQL_MODE=@@SQL_MODE; SET SQL_MODE='NO_AUTO_VALUE_ON_ZERO'; " +
               $"INSERT INTO `{ctx.DstDb}`.`{ItemTable}` ({string.Join(", ", columns.Select(c => $"`{c}`"))}) " +
               $"SELECT {string.Join(", ", select)} FROM `{ctx.SrcDb}`.`{ItemTable}` WHERE guid IN ({list}); SET SQL_MODE=@OLD_SQL_MODE;";
    }

    private static string BuildInsert(Ctx ctx, TransferTable rule, Dictionary<string, List<string>> dstCols, Dictionary<string, List<string>> srcCols)
    {
        if (!dstCols.TryGetValue(rule.Table, out var dst) || !srcCols.TryGetValue(rule.Table, out var src)) return null;
        var columns = dst.Where(c => src.Contains(c)).ToList();
        if (columns.Count == 0) return null;
        var where = WhereFor(rule, ctx);
        if (where == null) return null;
        var select = columns.Select(column => MappedExpr(rule, column, ctx));
        return "SET @OLD_SQL_MODE=@@SQL_MODE; SET SQL_MODE='NO_AUTO_VALUE_ON_ZERO'; " +
               $"INSERT INTO `{ctx.DstDb}`.`{rule.Table}` ({string.Join(", ", columns.Select(c => $"`{c}`"))}) " +
               $"SELECT {string.Join(", ", select)} FROM `{ctx.SrcDb}`.`{rule.Table}` WHERE {where}; SET SQL_MODE=@OLD_SQL_MODE;";
    }

    private static string MappedExpr(TransferTable rule, string column, Ctx ctx)
    {
        var low = column.ToLowerInvariant();
        if (rule.Table == "characters")
        {
            if (low == "guid") return ctx.CharGuid.ToString();
            if (low == "account") return ctx.AccountId.ToString();
            if (low == "deleteinfos_account" || low == "deleteinfos_name" || low == "deletedate") return "NULL";
            if (low == "online") return "0";
            return $"`{column}`";
        }
        if (Has(rule.GuidCols, low)) return ctx.CharGuid.ToString();
        if (Has(rule.ItemCols, low)) return CaseMap(column, ctx.Items);
        if (Has(rule.MailCols, low)) return CaseMap(column, ctx.Mails);
        if (Has(rule.PetCols, low)) return CaseMap(column, ctx.Pets);
        if (Has(rule.EqsetCols, low)) return CaseMap(column, ctx.Eqsets);
        return $"`{column}`";
    }

    private static bool Has(string[] list, string col) => list != null && list.Any(n => n.ToLowerInvariant() == col);

    private static string CaseMap(string column, Dictionary<int, int> map)
    {
        if (map == null || map.Count == 0) return $"`{column}`";
        var whens = string.Join(" ", map.Select(kv => $"WHEN {kv.Key} THEN {kv.Value}"));
        return $"CASE `{column}` {whens} ELSE `{column}` END";
    }

    private static string WhereFor(TransferTable rule, Ctx ctx)
    {
        switch (rule.Kind)
        {
            case "char": return $"guid = {ctx.OldGuid}";
            case "owner": return $"owner = {ctx.OldGuid}";
            case "mail": return $"receiver = {ctx.OldGuid}";
            case "bank": return $"owner_id = {ctx.OldGuid} AND owner_kind = 0";
            case "item":
                {
                    var list = string.Join(",", ctx.Items.Keys);
                    if (list.Length == 0) return null;
                    var extra = string.IsNullOrEmpty(rule.CharFilter) ? "" : $" AND `{rule.CharFilter}` = {ctx.OldGuid}";
                    return $"`{rule.ItemWhere}` IN ({list}){extra}";
                }
            case "mailitem":
                {
                    var list = string.Join(",", ctx.Mails.Keys);
                    return list.Length > 0 ? $"mail_id IN ({list})" : null;
                }
            case "pettable":
                {
                    var list = string.Join(",", ctx.Pets.Keys);
                    return list.Length > 0 ? $"guid IN ({list})" : null;
                }
            default: return null;
        }
    }

    private static List<string> DeleteStatements(string db, int guid, IEnumerable<int> itemIds, IEnumerable<int> mailIds, IEnumerable<int> petIds)
    {
        var items = itemIds?.ToList() ?? new List<int>();
        var mails = mailIds?.ToList() ?? new List<int>();
        var pets = petIds?.ToList() ?? new List<int>();
        var stmts = new List<string> { $"DELETE FROM `{db}`.`characters` WHERE guid = {guid}" };
        foreach (var rule in Tables)
        {
            if (rule.Table == "characters") continue;
            string where = null;
            switch (rule.Kind)
            {
                case "char": where = $"guid = {guid}"; break;
                case "owner": where = $"owner = {guid}"; break;
                case "mail": where = $"receiver = {guid}"; break;
                case "bank": where = $"owner_id = {guid} AND owner_kind = 0"; break;
                case "item":
                    where = items.Count > 0
                        ? $"`{rule.ItemWhere}` IN ({string.Join(",", items)})" + (string.IsNullOrEmpty(rule.CharFilter) ? "" : $" AND `{rule.CharFilter}` = {guid}")
                        : null;
                    break;
                case "mailitem": where = mails.Count > 0 ? $"mail_id IN ({string.Join(",", mails)})" : null; break;
                case "pettable": where = pets.Count > 0 ? $"guid IN ({string.Join(",", pets)})" : null; break;
            }
            if (where == null) continue;
            stmts.Add($"DELETE FROM `{db}`.`{rule.Table}` WHERE {where}");
        }
        if (items.Count > 0) stmts.Add($"DELETE FROM `{db}`.{ItemTable} WHERE guid IN ({string.Join(",", items)})");
        return stmts;
    }

    private async Task ExecChunksAsync(List<string> stmts)
    {
        for (var i = 0; i < stmts.Count; i += 40)
            await Db.ExecAsync(string.Join("; ", stmts.Skip(i).Take(40)));
    }

    private async Task RollbackAsync(string dstDb, int newGuid, IEnumerable<int> items, IEnumerable<int> mails, IEnumerable<int> pets)
        => await ExecChunksAsync(DeleteStatements(dstDb, newGuid, items, mails, pets));

    // ---------------------------------------------------------------- 备份 / 恢复
    private async Task BackupAsync(string db, int accountId, List<TransferCharacter> chars, string file)
    {
        var sb = new StringBuilder();
        sb.Append($"-- By leewheel 20261214 角色转服备份（源库 {db}，账号 {accountId}）\n");
        sb.Append("SET FOREIGN_KEY_CHECKS=0;\n");
        foreach (var item in chars)
        {
            sb.Append($"\n-- 角色 {item.Guid}（{item.Name}）\n");
            var itemIds = (await Db.QueryRowsAsync($"SELECT guid FROM {db}.{ItemTable} WHERE owner_guid = {item.Guid}")).Select(r => r[0].Trim()).Where(v => v.Length > 0).ToList();
            var mailIds = (await Db.QueryRowsAsync($"SELECT id FROM {db}.mail WHERE receiver = {item.Guid}")).Select(r => r[0].Trim()).Where(v => v.Length > 0).ToList();
            var petIds = (await Db.QueryRowsAsync($"SELECT id FROM {db}.character_pet WHERE owner = {item.Guid}")).Select(r => r[0].Trim()).Where(v => v.Length > 0).ToList();

            sb.Append(await DumpTableAsync(db, "characters", $"guid = {item.Guid}"));
            if (itemIds.Count > 0) sb.Append(await DumpTableAsync(db, ItemTable, $"guid IN ({string.Join(",", itemIds)})"));
            if (mailIds.Count > 0) sb.Append(await DumpTableAsync(db, "mail", $"id IN ({string.Join(",", mailIds)})"));
            if (petIds.Count > 0) sb.Append(await DumpTableAsync(db, "character_pet", $"id IN ({string.Join(",", petIds)})"));
            foreach (var rule in Tables)
            {
                if (rule.Table == "characters") continue;
                var where = BackupWhere(rule, item.Guid, itemIds, mailIds, petIds);
                if (where == null) continue;
                sb.Append(await DumpTableAsync(db, rule.Table, where));
            }
        }
        sb.Append("SET FOREIGN_KEY_CHECKS=1;\n");
        await File.WriteAllTextAsync(file, sb.ToString(), new UTF8Encoding(false));
    }

    private async Task<string> DumpTableAsync(string db, string table, string where)
    {
        try
        {
            var (code, stdout, _) = await Db.RunAsync("mysqldump.exe", new[]
            {
                "--no-create-info", "--skip-add-locks", "--complete-insert", "--skip-comments",
                "--default-character-set=utf8mb4", "--where", where, db, table,
            }, 300000);
            return code == 0 ? stdout : "";
        }
        catch { return ""; }
    }

    private static string BackupWhere(TransferTable rule, int guid, List<string> itemIds, List<string> mailIds, List<string> petIds)
    {
        switch (rule.Kind)
        {
            case "char": return $"guid = {guid}";
            case "owner": return $"owner = {guid}";
            case "mail": return $"receiver = {guid}";
            case "bank": return $"owner_id = {guid} AND owner_kind = 0";
            case "item":
                return itemIds.Count > 0
                    ? $"`{rule.ItemWhere}` IN ({string.Join(",", itemIds)})" + (string.IsNullOrEmpty(rule.CharFilter) ? "" : $" AND `{rule.CharFilter}` = {guid}")
                    : null;
            case "mailitem": return mailIds.Count > 0 ? $"mail_id IN ({string.Join(",", mailIds)})" : null;
            case "pettable": return petIds.Count > 0 ? $"guid IN ({string.Join(",", petIds)})" : null;
            default: return null;
        }
    }

    public async Task RestoreAsync(string file)
    {
        if (!File.Exists(file) || !file.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("找不到这份转服备份。");
        var (code, _, stderr) = await Db.RunAsync("mysql.exe", new[] { "--default-character-set=utf8mb4" }, 600000);
        // 上面那条只用于验证工具可用；真正的导入走标准输入流
        if (code != 0 && !string.IsNullOrWhiteSpace(stderr))
            throw new InvalidOperationException(stderr.Trim());

        var exe = Db.Bin("mysql.exe");
        var ini = Path.Combine(_realms.Root, "mysql", "admin-client.ini");
        var psi = new System.Diagnostics.ProcessStartInfo(exe)
        {
            WorkingDirectory = _realms.Root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (File.Exists(ini)) psi.ArgumentList.Add($"--defaults-file={ini}");
        else
        {
            psi.ArgumentList.Add("--host=127.0.0.1");
            psi.ArgumentList.Add($"--port={_realms.DbPort}");
            psi.ArgumentList.Add("--user=acore");
            psi.ArgumentList.Add("--password=acore");
        }
        psi.ArgumentList.Add("--default-character-set=utf8mb4");

        using var p = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("mysql 启动失败。");
        var errTask = p.StandardError.ReadToEndAsync();
        await using (var stream = File.OpenRead(file))
            await stream.CopyToAsync(p.StandardInput.BaseStream);
        p.StandardInput.Close();
        await p.WaitForExitAsync();
        var err = await errTask;
        if (p.ExitCode != 0)
            throw new InvalidOperationException(err.Trim().Split('\n').LastOrDefault(l => l.Trim().Length > 0) ?? $"恢复失败（退出码 {p.ExitCode}）");
    }

    public List<TransferBackup> ListBackups()
    {
        var list = new List<TransferBackup>();
        if (!Directory.Exists(BackupDir)) return list;
        foreach (var file in Directory.EnumerateFiles(BackupDir, "transfer-*.sql").OrderByDescending(f => f))
        {
            var info = new FileInfo(file);
            var meta = JsonUtil.ReadNode(Path.ChangeExtension(file, ".json"));
            TransferBackup item;
            if (meta != null)
            {
                item = new TransferBackup
                {
                    Name = Path.GetFileName(file),
                    File = file,
                    Size = info.Length,
                    CreatedAt = DateTime.TryParse(meta["CreatedAt"]?.ToString(), out var at) ? at : info.LastWriteTime,
                    From = meta["From"]?.ToString() ?? "",
                    To = meta["To"]?.ToString() ?? "",
                    Username = meta["Username"]?.ToString() ?? "",
                };
                if (meta["CharacterNames"] is System.Text.Json.Nodes.JsonArray arr)
                    item.CharacterNames = arr.Select(n => n?.ToString() ?? "").Where(n => n.Length > 0).ToList();
            }
            else
            {
                item = new TransferBackup { Name = Path.GetFileName(file), File = file, Size = info.Length, CreatedAt = info.LastWriteTime };
            }
            list.Add(item);
        }
        return list;
    }

    // ---------------------------------------------------------------- 小工具
    private async Task<int> NextFreeAsync(string db, string table, string column)
    {
        var text = (await Db.QueryScalarAsync($"SELECT IFNULL(MAX(`{column}`), 0) + 1 FROM `{db}`.`{table}`")).Trim();
        return int.TryParse(text, out var n) && n > 0 ? n : 1;
    }

    private async Task<Dictionary<string, List<string>>> ColumnsOfAsync(string db)
    {
        var rows = await Db.QueryRowsAsync(
            $"SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='{db}' ORDER BY ORDINAL_POSITION");
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Where(r => r.Count >= 2))
        {
            if (!map.TryGetValue(row[0], out var list)) map[row[0]] = list = new List<string>();
            list.Add(row[1]);
        }
        return map;
    }

    private async Task<Dictionary<int, int>> MapOfAsync(string sql, int start)
    {
        var rows = await Db.QueryRowsAsync(sql);
        var map = new Dictionary<int, int>();
        var index = 0;
        foreach (var row in rows)
        {
            if (row.Count == 0 || !int.TryParse(row[0].Trim(), out var old)) continue;
            map[old] = start + index;
            index++;
        }
        return map;
    }
}