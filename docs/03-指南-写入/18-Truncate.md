# 18 Truncate

> **一句话契约**：`db.Truncate<T>()` 渲染一条 `TRUNCATE TABLE`；SQLite 没有该语句，构建期抛 `NotSupportedException`（`Feature="TRUNCATE"`，报文含 "Delete"）让用户改用 `Delete`。

## ① 一句话契约

TRUNCATE 是 DDL 语义的清空，不是 DML 的逐行删。本库把“各家用什么引用符、能不能重置自增、事务里能不能跑”都收进方言守卫，跑之前就能看到结论。

## ② C# 例子

默认清空（取自 `TruncateTests.cs:181-193` 的端到端入口）：

```csharp
using WaahDBL;
using WaahDBL.Providers.PostgreSql;

var options = new WaahDBLOptions { Dialect = new PostgreSqlDialect() };
using (var db = new WaahDBLContext(options))
{
    db.Truncate<TinyProbe>();   // 守卫通过后下发 TRUNCATE TABLE
}
```

要求重置自增（仅 PostgreSQL 放行）：

```csharp
db.Truncate<TinyProbe>(IdentityReset.Restart);
```

不重置自增（`DialectDefault` / `Preserve`）：

```csharp
db.Truncate<TinyProbe>(IdentityReset.DialectDefault);
db.Truncate<TinyProbe>(IdentityReset.Preserve);
```

SQLite 上的否决（无需连库，守卫在构建期抛）：

```csharp
using (var db = new WaahDBLContext(new WaahDBLOptions { Dialect = new SqliteDialect() }))
{
    // var ex = Assert.Throws<NotSupportedException>(() => db.Truncate<TinyProbe>());
    // ex.Feature == "TRUNCATE"，ex.Message 含 "Delete"
}
```

## ③ 五方言 SQL 对照

带 schema 的默认形态（`RenderTruncate("dbo", "tiny", false)`；SQLite 无渲染，构建期否决）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `TRUNCATE TABLE [dbo].[tiny]` |
| PostgreSQL | `TRUNCATE TABLE "dbo"."tiny"` |
| MySQL | ``TRUNCATE TABLE `dbo`.`tiny` `` |
| Oracle | `TRUNCATE TABLE "dbo"."tiny"` |
| SQLite | 构建期抛 `NotSupportedException`（`Feature="TRUNCATE"`，报文含 "Delete"），无 SQL 下发 |

重置自增（`RenderTruncate("dbo", "tiny", true)`）：**`resetIdentity: true` 只有 PostgreSQL 渲染出 `RESTART IDENTITY`；SQL Server / MySQL / Oracle 的 `TRUNCATE` 本来就重置自增，拿到 `true` 后渲染出的 SQL 与 `false` 逐字相同**（即上表的默认形态），不会多出任何子句。SQLite 构建期否决。

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `TRUNCATE TABLE [dbo].[tiny]` |
| PostgreSQL | `TRUNCATE TABLE "dbo"."tiny" RESTART IDENTITY` |
| MySQL | ``TRUNCATE TABLE `dbo`.`tiny` `` |
| Oracle | `TRUNCATE TABLE "dbo"."tiny"` |
| SQLite | 构建期否决 `NotSupportedException`（`Feature="TRUNCATE"`），无 SQL 下发 |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

无 schema 时 SQL Server 渲染 `TRUNCATE TABLE [tiny]`；MySQL 折叠 schema 时渲染 ``TRUNCATE TABLE `dbo_tiny` ``；Oracle 折叠时渲染 `TRUNCATE TABLE "dbo_tiny"`——这三个是证据库里的独立渲染断言，非上面主表的改写。

**差异点评**：`RESTART IDENTITY` 是 PostgreSQL 独有后缀；SQL Server / MySQL 自动重置自增，因此显式 `Preserve` 反被否决；Oracle 不支持重置自增，`Restart` 被否决。SQLite 干脆没有 TRUNCATE 语句。

## ④ 风险与构建期否决

- **静默错风险（首要看这一条）**：MySQL / Oracle 的 TRUNCATE 属于 DDL，**隐式提交**未提交事务；在事务中调用会让前面的 `UPDATE` / `INSERT` 悄悄变成永久写入，且回滚无效。库对此在构建期抛 `InvalidOperationException`（证据库 :146-162），不要试图绕过；要可回滚的清空，用 `Delete` + `Where` 或 `AllowAllRows()`（见 [16 Update 与 Delete](16-Update与Delete.md)）。
- **构建期否决**：SQLite 能力位 `false` → `NotSupportedException`，`Feature="TRUNCATE"`，报文含 "Delete"（明确让用户改用 `Delete`）；Oracle 的 `Restart`、SQL Server / MySQL 的 `Preserve` 都否决 `NotSupportedException`；MySQL / Oracle 在事务内调用抛 `InvalidOperationException`。SQL Server / PostgreSQL 在事务内放行。
- **方言差异**：自增重置行为四家不同——PG 靠 `RESTART IDENTITY` 显式控制，SS / MY 自动重置，OR 不给重置。目录里 PG 的裁决是 `Restart → true` / `Preserve → false`，SS 的 `DialectDefault → false`。
- **逃生舱**：需要“TRUNCATE 语义 + 跨库一致”时，直接用 `Delete` 通道（SQLite 的报文就是这么建议的），代价是逐行删除的性能与日志量；真要方言原生 TRUNCATE，用 `db.Ado` 裸 SQL，自己承担事务边界校对。

## ⑤ 验证与出处

- 整句渲染：`WaahDBL.Dialect.Tests/Truncate/TruncateTests.cs:24-92`（SS 带/无 schema、MY 两点式/折叠、PG 默认/RESTART、OR 两点式/折叠），真实 `ToRendered()` 之外的 `ITruncateDialect.RenderTruncate` 断言。`resetIdentity:true` 下 SS / MY / OR 的整句为本次实测渲染（调用形态取自同文件 `:24-78`，那里 `true` 只有 PG 原文），见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §1.2。
- 守卫：同文件 `:96-177`（能力位、自增意图、事务隐式提交）、`:181-205`（`db.Truncate` 端到端否决，无需连接）。
- 覆盖性质：以上为**渲染 / 守卫断言，未跨库实跑**；文件头注释明确“真库上的表真的被清空、自增真的重置属 RealDb 冒烟测试的职责，这里只锁文本与否决分支”。
- 关联提案：`MyOrmDocs/02-Proposals/MyOrm-V69-Truncate-Implementation.md`。

上一篇：[17 Upsert](17-Upsert.md) · 下一篇：[19 Output 与 Returning](19-Output与Returning.md)
