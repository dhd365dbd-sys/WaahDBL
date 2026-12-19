# 43 冲突即跳过 IgnoreConflicts

> **一句话契约**：`InsertBuilder<T>.IgnoreConflicts()`（D392）表达**无键冲突即跳过**——任意唯一约束冲突都跳过该行、不更新、不报错；SQL Server / Oracle 做不到原生无键语义，构建期抛 `INSERT.IgnoreConflicts` 并引导到 `Upsert.DoNothing()`。

## ① C# 例子

```csharp
// 任意唯一约束冲突 → 跳过这一行，其他行照插
db.InsertInto<Order>()
  .Columns(x => new { x.LotNo, x.Seq })
  .Values(new Order { LotNo = "A", Seq = 1 })
  .IgnoreConflicts()
  .Execute();

// 带明确冲突键 → 用 Upsert（语义不同：可指定键、可返回）
db.InsertInto<Order>().On(x => x.LotNo).DoNothing()...   // 见 17 Upsert
```

**语义边界**（来自源码注释与账本 D392）：

- **无键**：不指定冲突目标，任意唯一约束冲突都跳过；没有更新分支。
- `NOT NULL` 违反**不是**冲突，仍报错。
- 批内重复**先到先得**；带目标的 `ON CONFLICT (id)` 时非目标唯一冲突**仍报错**（所以这里坚持无键语义）。
- `INSERT ... SELECT` 可用；`... RETURNING` 只返回真正插入的行。

## ② 五方言 SQL 对照

逐字取自 `Sources/tests/WaahDBL.Dialect.Tests/CrossDialect/75-InsertIgnoreConflictsTests.cs` 的 `Assert.Equal` 金样（`UpsertProbe` 实体，`[Table("tb_UpsertProbe", Schema="dbo")]`）：

| 方言 | `ToRendered().Sql` |
|---|---|
| PostgreSQL | `INSERT INTO "dbo"."tb_UpsertProbe" ("lot_no", "Seq") VALUES (@p0, @p1) ON CONFLICT DO NOTHING` |
| SQLite | `INSERT INTO "dbo"."tb_UpsertProbe" ("lot_no", "Seq") VALUES (@p0, @p1) ON CONFLICT DO NOTHING` |
| MySQL | ``INSERT INTO `dbo`.`tb_UpsertProbe` (`lot_no`, `Seq`) VALUES (@p0, @p1) ON DUPLICATE KEY UPDATE `lot_no` = `dbo`.`tb_UpsertProbe`.`lot_no` `` |
| SQL Server | 构建期抛 `NotSupportedException`，`Feature = "INSERT.IgnoreConflicts"`（引导 `Upsert.DoNothing()`） |
| Oracle | 同 SQL Server |

**子句顺序**（同一测试文件断言）：

- PG / SQLite：`ON CONFLICT DO NOTHING` 在 `VALUES` 之后、`RETURNING` 之前；`INSERT ... SELECT` 时冲突子句在 `SELECT` 之后。
- MySQL：用同值 `ON DUPLICATE KEY UPDATE 首列 = 表.首列` 模拟跳过，**不产生 `INSERT IGNORE`**（断言 `Assert.DoesNotContain("INSERT IGNORE", sql)`）。

## ③ 风险与构建期否决

- **互斥守卫**（P-01 多出口）：与 `DefaultValues()` 双向互斥（两种调用顺序都抛）；重复调用抛；`ExecuteBulk` / `ExecuteBulkAsync` / `ExecuteBulkInTransaction` 三个批量通道全部拒绝——驱动原生批量不解析 SQL 冲突子句，放行会静默跳过失效。
- **能力位**：`SupportsKeylessConflictSkip`（PG / MySQL / SQLite = true，SS / Oracle = false，fail-closed）；总能力位随之到 **61 个 = 59 bool + 2 枚举**。
- **真库证据边界**：D392 新增的 7 条真库用例**仅在 SQLite 实跑 7/7**；其余四家只编译通过、环境恢复后待补跑。不要把它当「五库真并发验过」。

## ④ 验证与出处

- 方言金样 + 全部守卫：`Sources/tests/WaahDBL.Dialect.Tests/CrossDialect/75-InsertIgnoreConflictsTests.cs`（+15 方言用例）。
- 真库：`Sources/tests/WaahDBL.RealDb.Tests/02-Insert/13-IgnoreConflictsTests.cs`（SQLite 7/7）。
- 变异：`dml-insert-ignore-*` **20/20 KILLED**（216 → 236）。
- 决策：`MyOrmDocs/04-Decisions/Decision-Register.md` D392；缺口基线 `MyOrmDocs/02-Proposals/MyOrm-V83-DML-Gap-Baseline.md` A1 项。

相关：[15 Insert](15-Insert.md) · [17 Upsert](17-Upsert.md) · [42 DDL 概览](../03-指南-DDL/42-DDL概览.md) · [34 构建期否决清单](../07-风险与边界/34-构建期否决清单.md)
