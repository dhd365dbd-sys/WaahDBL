# 01 为什么是 WaahDBL

> **一句话契约**：WaahDBL 让会写 SQL 的开发者用 C# 拼出**可预期、可预览**的 SQL；它不替你隐藏 SQL，也不会在你看不见的地方改写 SQL。

## 它是什么

WaahDBL 是一个纯 C#（net8.0）的跨方言**数据库语言层**，覆盖五家数据库：SQL Server、PostgreSQL、MySQL、Oracle、SQLite。DML（查询 / 写入）与 DDL（建表 / 改表 / 索引 / 约束 / schema）都在同一个库里，SQL 逐字可见。它的定位由一句话决定：

> **目标用户是会写 SQL 的开发者，不是「不想学 SQL 的人」。**

因此它明确**不做**这些：

- **不做 change tracking**：没有实体状态跟踪，一个 Context 对应一次业务动作，用完即弃。
- **不做自动迁移**：DDL 由你显式声明、可预览、可审核，但库不会拿「实体现状 vs 数据库现状」自动生成变更脚本——那是隐式状态，与「`ToRendered()` 就是全部 SQL」冲突。
- **不做 LINQ 黑盒翻译**：你写的表达式树翻译成什么 SQL，可以逐字看到。
- **不做全局过滤**（软删除 / 多租户的隐形 `WHERE`）：注入点太多，漏一个就静默返回错数据。推荐写法见 `MyOrmDocs/02-Proposals/P20-软删除与租户过滤的推荐写法.md`。

## 两条护城河

### ① 构建期否决，绝不静默降级

库做不到的事，会在**构建期**抛 `NotSupportedException`，并且报文告诉你四件事：哪个功能（Feature）、哪个方言、为什么、两条出路。它不会「换个近似写法悄悄跑」，因为静默降级 = 你以为是 A，库执行成 B，而且不报错。

```csharp
// Oracle 不支持 MULTISET / 某些排序分页形态时，渲染阶段直接抛，
// 而不是给你一条语义已经变了的 SQL
db.From<Order>().Select(x => x).Skip(10).Take(5).ToRendered();
```

### ② SQL 在任何执行之前都可见

```csharp
RenderedSql sql = db.From<Order>().Where(o => o.Status == "Paid").ToRendered();
Console.WriteLine(sql.Sql);
// SQL Server: SELECT [Id], ... FROM [dbo].[t_order] WHERE [status] = @p0
```

`ToRendered()` 返回的就是即将执行的那条 SQL，不是「示例」。参数在 `sql.Parameters` 里。
**注意**：「渲染对」不等于「真跑过」——本手册每张契约卡的「验证与出处」段会明确告诉你这条 SQL 是只有渲染断言，还是跨五库真库实跑过。

## 三条铁律（理解它们，就理解了这个库的所有取舍）

1. **核心包 0 驱动依赖**：核心 `WaahDBL.dll` 只依赖 `System.Data.Common`，不含任何数据库驱动。驱动在五个独立的 Provider 包里。
2. **方言事实只进能力位**：所有「某方言支持什么」的事实集中在 `DialectCapabilities`（61 个属性，59 个 bool + 2 个枚举）。库内部禁止按方言名字符串分支判断能力；DDL 的方言差异另由渲染器在构建期直接抛，不占能力位。
3. **关键能力必须跨五库真库实跑**：不是「渲染出来像」就算数。DDL 已有 590 条真库过滤用例（D364–D391）。

## 什么时候**不**该用 WaahDBL

- 你希望「完全不懂 SQL，拖拖拽拽就生成查询」——那不是这个库的目标。
- 你需要 change tracking、自动迁移、LINQ 全量翻译——本库刻意不做，硬套只会别扭。
- 你要的某能力只有**一家**数据库有（如 `DISTINCT ON`、`PIVOT`、`ILIKE`）——本库倾向于不提供跨方言 API，详见 [36 刻意不做的能力](../07-风险与边界/36-刻意不做的能力.md)。

## 下一步

- [02 安装与方言选择](02-安装与方言选择.md)
- [03 三分钟跑通](03-三分钟跑通.md)
- [42 DDL 概览](../03-指南-DDL/42-DDL概览.md)——建表 / 改表 / 索引 / 约束 / schema，SQL 可预览
- [43 冲突即跳过 IgnoreConflicts](../03-指南-写入/43-冲突即跳过IgnoreConflicts.md)——D392 新能力
