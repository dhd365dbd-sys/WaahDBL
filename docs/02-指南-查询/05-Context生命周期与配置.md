# 05 Context 生命周期与配置

> **一句话契约**：`WaahDBLContext` 是一次业务动作的短命容器——`Dialect` 在构造时固定并决定全部 SQL，没有 change tracking，`ToRendered()` 不连库。

> 上一篇：[03 三分钟跑通](../01-入门/03-三分钟跑通.md)　｜　下一篇：[06 From / Join / 别名 / TableSlot](06-From-Join-别名-TableSlot.md)

## ① 一句话契约

一个 Context 由 `WaahDBLOptions` 构造，`Dialect` 是唯一的方言事实来源：同一个查询链换 `Dialect` 就换 SQL，而不是从连接串里猜。它不跟踪实体状态，生命周期跟着一次业务动作走。`ToRendered()` 在任何执行之前吐出真实 SQL，这是本库最重要的调试入口。

## ② C# 例子

装配一个 Context，然后分别「看 SQL」与「真执行」（完整可抄，方言包按目标库换一个）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

var options = new WaahDBLOptions
{
    ConnectionString = "...",
    Dialect = new SqlServerDialect(),   // 构造期固定：运行中不能换方言
};
using (var db = new WaahDBLContext(options))
{
    // 看 SQL：不连库、不执行
    RenderedSql rendered = db.From<TinyProbe>().ToRendered();
    Console.WriteLine(rendered.Sql);

    // 真执行：连库、物化结果
    List<TinyProbe> rows = db.From<TinyProbe>().ToList();
}
```

带表别名时只是多一个参数，Context 的配置方式不变：

```csharp
string sql = db.From<TinyProbe>("t").ToRendered().Sql;
```

> 方言装配的取舍见 [02 安装与方言选择](../01-入门/02-安装与方言选择.md)；首次跑通见 [03 三分钟跑通](../01-入门/03-三分钟跑通.md)。

## ③ 五方言 SQL 对照

同一句 `db.From<TinyProbe>().ToRendered().Sql`，只换 `Dialect`：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no] FROM [dbo].[tiny]` |
| PostgreSQL | `SELECT "Id", "lot_no" FROM "dbo"."tiny"` |
| MySQL | ``SELECT `Id`, `lot_no` FROM `dbo`.`tiny` `` |
| Oracle | `SELECT "Id", "lot_no" FROM "dbo"."tiny"` |
| SQLite | `SELECT "Id", "lot_no" FROM "dbo"."tiny"` |

带别名 `db.From<TinyProbe>("t").ToRendered().Sql`：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [t].[Id], [t].[lot_no] FROM [dbo].[tiny] AS [t]` |
| PostgreSQL | `SELECT "t"."Id", "t"."lot_no" FROM "dbo"."tiny" AS "t"` |
| MySQL | ``SELECT `t`.`Id`, `t`.`lot_no` FROM `dbo`.`tiny` AS `t` `` |
| Oracle | `SELECT "t"."Id", "t"."lot_no" FROM "dbo"."tiny" "t"` |
| SQLite | `SELECT "t"."Id", "t"."lot_no" FROM "dbo"."tiny" AS "t"` |

**差异点评**：SQL 骨架完全一样，差别只有两处——标识符引用符（`[]` / `""` / 反引号），以及 **Oracle 表别名不带 `AS`**（写 `FROM t AS x` 会 ORA-00933）。这正是「方言差异集中在渲染层」的直观体现。

## ④ 风险与构建期否决

- **静默错风险**：以为改 `ConnectionString` 就能换方言。不会——`Dialect` 才是事实来源；连错库时 SQL 仍按旧方言渲染。
- **静默错风险**：拿 `ToRendered()` 当「这条 SQL 在目标库能跑」的证明。它只渲染不连库，跨库语义（例如 Oracle 空串即 NULL）要靠真库用例。
- **生命周期**：没有 change tracking，`ToList()` 出来的对象不属于这个 Context；不要长期持有 Context、不要跨线程共享。一个 Context 对应一次业务动作。
- **构建期否决**：本章的两组 SQL 无构建期否决；但手写裸 SQL 时给 Oracle 补上 `AS` 会得到 ORA-00933——渲染器已自动处理，别在逃生舱里把它加回来。
- **逃生舱**：确实要绕开查询链时用 `db.Ado` 或 `Sql.Raw<T>()`；代价是方言差异不再由渲染器兜底，见 [24 CASE / Cast / Sql.Raw](../04-表达式/24-CASE-Cast-SqlRaw.md) 与 [30 原生 SQL 与存储过程](../05-进阶/30-原生SQL与存储过程.md)。

## ⑤ 验证与出处

- 最简构造逐字取自 `SqlServer/SqlServerGoldenTests.cs:34`、`PostgreSql/PostgreSqlGoldenTests.cs:30`、`MySql/MySqlGoldenTests.cs:29`、`Oracle/OracleGoldenTests.cs:34`、`Sqlite/SqliteGeneratedGoldenTests.cs:34`；带别名见各家同文件 `:45/:41/:40/:50/:45`。路径相对 `Sources/tests/`。
- 以上**仅为渲染断言（`Assert.Equal`），未跨库实跑**；本页只证明渲染结果。
- 设计取舍：核心包 0 驱动依赖、Provider 各绑一个方言（D37），装配方式见 [02 安装与方言选择](../01-入门/02-安装与方言选择.md)。否决清单速查见 [34 构建期否决清单](../07-风险与边界/34-构建期否决清单.md)。
