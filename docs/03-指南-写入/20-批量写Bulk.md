# 20 批量写 Bulk

> **一句话契约**：V71 起独立的 `BulkInsert` 入口已删除，批量写统一走 `InsertInto<T>().Values(IEnumerable<T>)`；批量通道不经过 `ParameterBinder`，值归一改在 `BulkValueNormalizer`，且不支持 `TimeSpan` / `DateTimeOffset`（设计取舍，项目记忆）。

## ① 一句话契约

“批量”不是另一个 API，而是同一条写链喂进集合：Insert 走 `.Values(IEnumerable<T>)`，Update / Delete 走 `.Set(...).Values(rows)` / `.Values(rows)`。宽表按「参数上限 ÷ 列数」封顶分块，避免撞数据库的绑定变量上限。

## ② C# 例子

批量 Insert（唯一入口，取自 `06-BulkRenderingTests.cs`）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

var options = new WaahDBLOptions { Dialect = new SqlServerDialect() };
using (var db = new WaahDBLContext(options))
{
    var rows = new[]
    {
        new PpLotDetail { LotNo = "A", Seq = 1 },
        new PpLotDetail { LotNo = "B", Seq = 2 },
    };
    string sql = db.InsertInto<PpLotDetail>()
        .Columns(p => new { p.LotNo, p.Seq })
        .Values(rows)
        .ToRendered().Sql;
}
```

批量 Update（同值生成常量 `SET` + `WHERE IN`，取自 `BulkOperationTests.cs:143-165`）：

```csharp
int affected = db.Update<OrderProbe>()
    .Set(o => o.Status)
    .Values(rows)
    .BatchSize(2)          // 5 行 / 2 → 3 条 SQL
    .Execute();
```

批量 Delete（按主键生成 `IN`，取自 `BulkOperationTests.cs:269-283`）：

```csharp
string sql = db.Delete<OrderProbe>()
    .Values(rows)
    .ToRendered().Sql;
```

## ③ 五方言 SQL 对照

批量 Insert 的整句此前只覆盖 SS / OR（与 [15 Insert](15-Insert.md) 同一条 Golden）；PG / MySQL / SQLite 三行由实测渲染补全：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `INSERT INTO [dbo].[tb_PP_Lotdetail] ([lot_no], [Seq]) VALUES (@p0, @p1), (@p2, @p3)` |
| PostgreSQL | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") VALUES (@p0, @p1), (@p2, @p3)` |
| MySQL | ``INSERT INTO `dbo`.`tb_PP_Lotdetail` (`lot_no`, `Seq`) VALUES (@p0, @p1), (@p2, @p3)`` |
| Oracle | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") SELECT :p0, :p1 FROM dual UNION ALL SELECT :p2, :p3 FROM dual` |
| SQLite | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") VALUES (@p0, @p1), (@p2, @p3)` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

上面 ② 的 `.Set(...).Values(rows)` / `.Values(rows)` 是 **L2 多值写**（把行摊成 `SET 常量` + `WHERE IN` / `VALUES` 组），它的整句证据弱——只有 TestDialect 整句与片段：

| 形态 | `ToRendered().Sql` |
|---|---|
| 批量 Delete（TestDialect 整句） | `DELETE FROM "dbo"."t_order" WHERE "Id" IN (@p0, @p1, @p2)` |
| 批量 Update 同值（TestDialect 片段） | `Contains("SET \"status\" = @p0")` + `Contains("WHERE \"Id\" IN (@p1, @p2, @p3)")`，**仅片段断言，无整句 Golden** |
| SS / PG / MY / OR / LT | ⚠ 无五方言整句 Golden（L2 形态） |

但**超过参数上限走 L3**（临时表 staging 中转）时，落目标 SQL 由方言钩子 `IUpdateDeleteBulkDialect` 渲染，SS / PG / MY / OR 四家都有**真方言整句**（不是测试替身）。注意：这是库内部 staging 通道生成的 SQL，SQL 文本里是暂存表名（`#t` / `"t"`），**不是** ② 里 `.Values(rows)` 链的直接输出：

批量 Update（staging → 目标，`35-UpdateDeleteBulkRenderingTests.cs`，逐字）：

| 方言 | SQL（`RenderUpdateFromStaging`） |
|---|---|
| SQL Server | `UPDATE [dbo].[tiny] SET [lot_no] = [s].[lot_no] FROM [#t] AS [s] WHERE [dbo].[tiny].[Id] = [s].[Id]` |
| PostgreSQL | `UPDATE "dbo"."tiny" AS "t" SET "lot_no" = "s"."lot_no" FROM "t" AS "s" WHERE "t"."Id" = "s"."Id"` |
| MySQL | ``UPDATE `dbo`.`tiny` AS `t` INNER JOIN `t` AS `s` ON `t`.`Id` = `s`.`Id` SET `t`.`lot_no` = `s`.`lot_no` `` |
| Oracle | `MERGE INTO "dbo"."tiny" "t" USING "t" "s" ON ("t"."Id" = "s"."Id") WHEN MATCHED THEN UPDATE SET "t"."lot_no" = "s"."lot_no"` |
| SQLite | ⚠ 该文件无 SqliteDialect 用例 |

批量 Delete（staging → 目标，同文件，逐字）：

| 方言 | SQL（`RenderDeleteFromStaging`） |
|---|---|
| SQL Server | `DELETE [t] FROM [dbo].[tiny] AS [t] INNER JOIN [#t] AS [s] ON [t].[Id] = [s].[Id]` |
| PostgreSQL | `DELETE FROM "dbo"."tiny" AS "t" USING "t" AS "s" WHERE "t"."Id" = "s"."Id"` |
| MySQL | ``DELETE FROM `dbo`.`tiny` WHERE `Id` IN (SELECT `Id` FROM `t`)`` |
| Oracle | `DELETE FROM "dbo"."tiny" WHERE "Id" IN (SELECT "Id" FROM "t")` |
| SQLite | ⚠ 该文件无 SqliteDialect 用例 |

**差异点评**：同样是 staging 落目标，SS 用 `UPDATE … FROM` / `DELETE … FROM JOIN`，PG 用 `UPDATE … FROM` / `DELETE … USING`，MySQL 用 `UPDATE … JOIN` / 子查询 `IN`，Oracle 统一走 `MERGE` / 子查询 `IN`——四家没有一句相同。另一个容易混淆的证据：L2/L3 **策略裁决**测试里的 `new RenderedSql("UPDATE [staging]", ...)` 是**测试替身**，不是任何真实方言的渲染结果，不能拿来当 SQL 证据；它与上表 35 号文件的真方言钩子断言是两回事。`ExecuteBulk` 的断言也只是 `Contains("INSERT INTO")` / `Contains("VALUES")` 片段。

## ④ 风险与构建期否决

- **静默错风险（首要看这一条）**：批量通道**不经过 `ParameterBinder`**，值归一发生在 `BulkValueNormalizer`（设计取舍，项目记忆）。这意味着普通写链上依赖 `ParameterBinder` 做的转换在批量通道里不走同一条路——尤其**有值转换器的列**（见 [25 值转换器](../04-表达式/25-值转换器.md)）。真实事故：原生批量通道曾把 `5.00` 元写成 `7` 分且不报错，因为转换器没被应用。凡带转换器列，原生批量通道会构建期否决，别想办法绕过。
- **静默错风险**：批量通道**不支持 `TimeSpan` / `DateTimeOffset`**（设计取舍，项目记忆）。喂进去要么被否决要么值不对，务必在实体上换成受支持的时间类型。
- **构建期否决 / 护栏**：空集合 `.Execute()` 返回 0 且**不发 SQL**（`BulkOperationTests.cs:70-84`）；宽表按「参数上限 ÷ 列数」封顶分块（设计取舍），列越多每块行数越少，别假设一次调用固定写多少行；`.BatchSize(n)` 可显式控制分块。
- **方言差异**：批量 Insert 的多行形态只有 SS（多组 `VALUES`）与 OR（`UNION ALL`）有整句；其余三家无整句 Golden，别据“和 Insert 一样”就假定渲染文本。批量 Update / Delete 走 L3 时四家形态各异（见上表），且 staging 表名会出现在 SQL 里——那是正常的中转通道，不要当成写错了表名。
- **逃生舱**：需要真正的数据库原生批量拷贝（`SqlBulkCopy` / `COPY` / `LOAD DATA`）时，注意这与本页的“多值写”是两件事：原生通道对转换器列有否决（见 [25](../04-表达式/25-值转换器.md)），使用前后要独立核对值归一。

## ⑤ 验证与出处

- 批量 Insert 整句：`WaahDBL.Dialect.Tests/CrossDialect/06-BulkRenderingTests.cs:32-36,53-55,75-78,98-101`；TestDialect `WaahDBL.Core.Tests/BulkOperationTests.cs:45-48`（多行）、`:63-66`（不写列）。PG / MY / LT 三行的整句为本次实测渲染，见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §1.1。
- 批量 Update / Delete（L2 多值写）：`WaahDBL.Core.Tests/BulkOperationTests.cs:160-164`（同值片段）、`:269-282`（Delete TestDialect 整句）、`:86-140`（分块），无五方言整句。
- 批量 Update / Delete（L3 staging 落目标）：`WaahDBL.Dialect.Tests/CrossDialect/35-UpdateDeleteBulkRenderingTests.cs:84-169`（SS / PG / MY / OR 四方言整句，方言钩子直调；LT 无覆盖）。
- 策略 / 原生通道：`WaahDBL.Core.Tests/DmlBulkStrategyTests.cs:74-261`（SQL 为测试替身，不代表真实方言）、`BulkInsert/ExecuteBulkTests.cs:26-238`（仅 `Contains` 片段）。
- 覆盖性质：全部为**渲染 / 片段 / 替身断言，未跨库实跑**；L2 形态无五方言整句，L3 staging 形态有 SS/PG/MY/OR 四家整句。
- 关联提案：`MyOrmDocs/02-Proposals/MyOrm-V11-DML-Api-Design.md`；V71（统一入口）、V74（实体直传批量），见测试文件头注释。参数上限分块、`BulkValueNormalizer`、不支持 `TimeSpan`/`DateTimeOffset` 为设计取舍（项目记忆）。

上一篇：[19 Output 与 Returning](19-Output与Returning.md) · 下一篇：[21 Sql.Func 全景](../04-表达式/21-SqlFunc全景.md)
