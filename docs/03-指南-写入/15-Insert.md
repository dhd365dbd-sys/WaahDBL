# 15 Insert

> **一句话契约**：`InsertInto<T>().Values(...)` 是唯一的写入口，`Values` 只收 `T` / `IEnumerable<T>` 实体（旧 `params object[]` 已删）；列按位置对齐，显式列清单含自增列构建期抛。

## ① 一句话契约

一行或多行实体都走同一条 `.Columns(...).Values(...)` 链；值按**位置**对齐到列清单，不按名字。库拒绝把自增列写进显式列清单，也拒绝 `From(q)` 与 `Values(row)` 同时出现——两处都是构建期否决，不是运行期猜。

## ② C# 例子

显式列清单 + 两行实体（基本用法，取自 `06-BulkRenderingTests.cs`）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

var options = new WaahDBLOptions { Dialect = new SqlServerDialect() };
using (var db = new WaahDBLContext(options))
{
    string sql = db.InsertInto<PpLotDetail>()
        .Columns(p => new { p.LotNo, p.Seq })
        .Values(new[]
        {
            new PpLotDetail { LotNo = "A", Seq = 1 },
            new PpLotDetail { LotNo = "B", Seq = 2 },
        })
        .ToRendered().Sql;
}
```

不写列清单（自动排除自增列，按实体属性顺序取整行）：

```csharp
string sql = db.InsertInto<PpLotDetail>()
    .Values(new[] { new PpLotDetail { LotNo = "A", Seq = 1 } })
    .ToRendered().Sql;
```

单行实体（Oracle 仍走 `VALUES`，见下表）：

```csharp
string sql = db.InsertInto<PpLotDetail>()
    .Columns(p => new { p.LotNo, p.Seq })
    .Values(new PpLotDetail { LotNo = "A", Seq = 1 })
    .ToRendered().Sql;
```

## ③ 五方言 SQL 对照

同一句 `db.InsertInto<PpLotDetail>().Columns(p => new { p.LotNo, p.Seq }).Values(new[]{ A/1, B/2 }).ToRendered().Sql`：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `INSERT INTO [dbo].[tb_PP_Lotdetail] ([lot_no], [Seq]) VALUES (@p0, @p1), (@p2, @p3)` |
| PostgreSQL | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") VALUES (@p0, @p1), (@p2, @p3)` |
| MySQL | ``INSERT INTO `dbo`.`tb_PP_Lotdetail` (`lot_no`, `Seq`) VALUES (@p0, @p1), (@p2, @p3)`` |
| Oracle | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") SELECT :p0, :p1 FROM dual UNION ALL SELECT :p2, :p3 FROM dual` |
| SQLite | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") VALUES (@p0, @p1), (@p2, @p3)` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

不写列清单时（自动排除自增 `Id`），五方言实测整句：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `INSERT INTO [dbo].[tb_PP_Lotdetail] ([lot_no], [Barcode], [Seq], [qty], [created_at]) VALUES (@p0, @p1, @p2, @p3, @p4), (@p5, @p6, @p7, @p8, @p9)` |
| PostgreSQL | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Barcode", "Seq", "qty", "created_at") VALUES (@p0, @p1, @p2, @p3, @p4), (@p5, @p6, @p7, @p8, @p9)` |
| MySQL | ``INSERT INTO `dbo`.`tb_PP_Lotdetail` (`lot_no`, `Barcode`, `Seq`, `qty`, `created_at`) VALUES (@p0, @p1, @p2, @p3, @p4), (@p5, @p6, @p7, @p8, @p9)`` |
| Oracle | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Barcode", "Seq", "qty", "created_at") SELECT :p0, :p1, :p2, :p3, :p4 FROM dual UNION ALL SELECT :p5, :p6, :p7, :p8, :p9 FROM dual` |
| SQLite | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Barcode", "Seq", "qty", "created_at") VALUES (@p0, @p1, @p2, @p3, @p4), (@p5, @p6, @p7, @p8, @p9)` |

★ 实测渲染（非 Golden 断言），见 [39 章 §1.1b](../07-风险与边界/39-实测渲染补全清单.md)。自增 `Id` 五家都不进列清单；Oracle 多行仍走 `UNION ALL`。

单行实体（`Values(T)`，显式列 `LotNo, Seq`）五方言实测整句：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `INSERT INTO [dbo].[tb_PP_Lotdetail] ([lot_no], [Seq]) VALUES (@p0, @p1)` |
| PostgreSQL | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") VALUES (@p0, @p1)` |
| MySQL | ``INSERT INTO `dbo`.`tb_PP_Lotdetail` (`lot_no`, `Seq`) VALUES (@p0, @p1)`` |
| Oracle | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") VALUES (:p0, :p1)` |
| SQLite | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Seq") VALUES (@p0, @p1)` |

★ 实测渲染（非 Golden 断言），见 [39 章 §1.1b](../07-风险与边界/39-实测渲染补全清单.md)。单行时 Oracle 也走 `VALUES`，只有多行才展开成 `UNION ALL`。

INSERT 里的 `DEFAULT` 占位（`ValuesRaw` + `Sql.Default<string>()`，调用链取自 [39 章 §1.7](../07-风险与边界/39-实测渲染补全清单.md)）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `INSERT INTO [dbo].[tb_PP_Lotdetail] ([lot_no], [Barcode]) VALUES (@p0, DEFAULT)` |
| PostgreSQL | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Barcode") VALUES (@p0, DEFAULT)` |
| MySQL | ``INSERT INTO `dbo`.`tb_PP_Lotdetail` (`lot_no`, `Barcode`) VALUES (@p0, DEFAULT)`` |
| Oracle | `INSERT INTO "dbo"."tb_PP_Lotdetail" ("lot_no", "Barcode") VALUES (:p0, DEFAULT)` |
| SQLite | 构建期否决 `NotSupportedException`（`Feature="INSERT DEFAULT"`）——SQLite 的 `VALUES` 列表不接受 `DEFAULT`，无等价改写；出路是把该属性从 `ValuesRaw` 对象里省掉，让列不进清单 |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

**差异点评**：多行形态只有 Oracle 不同——用 `SELECT … FROM dual UNION ALL`（单行才回退到 `VALUES`），其余四家用多组 `VALUES`。Oracle 参数前缀是 `:pN`，其余四家是 `@pN`。PG / MySQL / SQLite 的多行整句此前没有 Golden，本次由实测渲染补全（见上表 ★）。

## ④ 风险与构建期否决

- **静默错风险（首要看这一条）**：`Values` 只接受实体，`params object[]` 已删除（设计取舍，项目记忆）。旧式按参数位置写值的写法，两处都要手写列序——一旦 `Columns` 顺序与实体属性顺序写反，值会被写到错列且**不报任何错**（数字列尤其隐蔽）。现在只能传实体，但**位置对齐**的本质没变：`.Columns(p => new { p.LotNo, p.Seq })` 的书写顺序就是写列顺序，务必与预期一致。
- **构建期否决**：显式列清单含自增列 → 五方言 `NotSupportedException`，报文含 "自增列" / "IDENTITY_INSERT"（`Feature` 未断言）；`.From(q)` 与 `.Values(row)` 同时出现 → `InvalidOperationException` 含 "From"（两者互斥，前者是查询来源通道，后者是实体通道）。
- **构建期否决**：嵌套 `DEFAULT` 五家都否决（`Feature="DEFAULT"`）；`DEFAULT` 作为整值在 SQLite 否决（`Feature="INSERT DEFAULT"`），其余四家的整句已由实测渲染补全（见 ③ 的 `DEFAULT` 占位表）。`ValuesRaw` 里的 `Now()` 翻译仍是片段级：SS `SYSDATETIME()` / PG `LOCALTIMESTAMP` / MY `NOW(3)` / OR `LOCALTIMESTAMP` / LT `strftime(`，无整句 Golden。
- **方言差异**：多行写法的两家分化见上表点评；`Output` 回读的可用性另见 [19 Output 与 Returning](19-Output与Returning.md)（MySQL / Oracle 构建期否决）。

## ⑤ 验证与出处

- 整句 SQL：`WaahDBL.Dialect.Tests/CrossDialect/06-BulkRenderingTests.cs:32-36,53-55,75-78,98-101`；TestDialect 整句 `WaahDBL.Core.Tests/BulkOperationTests.cs:45-48`（`INSERT INTO "dbo"."t_order" ("lot_no", "qty") VALUES (@p0, @p1), (@p2, @p3)`）。
- 片段断言：`WaahDBL.Dialect.Tests/CrossDialect/60-InsertValuesRawTests.cs:43-130`（`Now()` 翻译，仅片段）；`DEFAULT` 占位的五方言整句为本次实测渲染，调用链逐字取自该文件 `:79-96`，见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §1.7。
- 守卫断言：`WaahDBL.Dialect.Tests/CrossDialect/36-InsertFromMutualExclusionTests.cs:35-66`、`38-InsertIdentityGuardTests.cs:55-92`（均无整句 SQL）。
- 覆盖性质：以上均为**渲染 / 片段 / 守卫断言，未跨库实跑**；PG / MySQL / SQLite 的批量 Insert 与 `DEFAULT` 占位整句为本次实测渲染（非 Golden 断言，未入测试基线）。
- 关联提案：`MyOrmDocs/02-Proposals/MyOrm-V11-DML-Api-Design.md`（写入 API 设计）。`params object[]` 删除为设计取舍（项目记忆），本页不复述论证。

上一篇：[14 窗口函数](../02-指南-查询/14-窗口函数.md) · 下一篇：[16 Update 与 Delete](16-Update与Delete.md)
