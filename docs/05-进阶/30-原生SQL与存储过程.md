# 30 原生 SQL 与存储过程

> **一句话契约**：`db.Ado` 把连接层原样暴露给你（SQL 文本由你写、参数由你绑），`db.Ado.Proc(name)` 用 `ProcBuilder` 串 IN / OUT / INOUT；框架只在类型绑定与 Oracle 按名绑定上设几个明确的闸门。

## ① 一句话契约

高级查询链不满足时，用 `db.Ado` 直接发命令。它不是「另一套 ORM」，只是把 ADO.NET 的能力按本库的连接 / 路由 / 事务模型重新组织了一遍。存储过程通过 `ProcBuilder` 声明参数方向与返回。

## ② C# 例子

```csharp
using System.Data;
using WaahDBL;

using (var db = new WaahDBLContext(options))
{
    int n = db.Ado.ExecuteSql(
        "UPDATE dbo.t_order SET qty = @qty WHERE id = @id",
        new { qty = 5m, id = 1 });

    int count = db.Ado.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.t_order");

    using (var rdr = db.Ado.ExecuteReader("SELECT id, qty FROM dbo.t_order"))
    {
        while (rdr.Read()) { /* ... */ }
    }

    DataTable dt = db.Ado.ExecuteDataTable("SELECT id, qty FROM dbo.t_order");
    DataSet ds = db.Ado.ExecuteDataset("SELECT * FROM dbo.t_order; SELECT * FROM dbo.t_detail");
    long id = db.Ado.LastInsertId();
}
```

```csharp
// ProcBuilder：IN / OUT / INOUT / 超时 / 结果
var proc = db.Ado.Proc("dbo.usp_recalc")
    .In("orderId", 1)
    .In("at", DateTime.UtcNow, DbType.DateTime2)
    .Out<int>("affected")
    .CommandTimeout(30);

int affected = proc.ExecuteWithOutput<int>("affected");
List<OrderRow> rows = proc.Query<OrderRow>();
int rowsChanged = proc.Execute();
```

> `CommandTimeout(30)` 这个 fluent 方法已有真库用例：`RealDb.Tests/06-Functions/17-ProcCommandTimeoutTests.cs` 用「3 秒慢过程配 `CommandTimeout(1)`，约 1 秒处抛且耗时 < 2.5 秒」的双断言，证明这一位确实下传到 `DbCommand.CommandTimeout`。注意它只有真库耗时证明，没有「直接断言 `DbCommand.CommandTimeout == n`」的核心层用例（见 [38 测试覆盖边界](../07-风险与边界/38-测试覆盖边界与未测功能.md) §①）。全局 `options.CommandTimeout` 是另一条路径，别把两者混为一谈。

`InOut` 有 2 参、3 参（带 size）、4 参（显式 `DbType` + size）重载。需要驱动按特定类型绑定 OUT 参数时用 4 参——真库用例（`RealDb.Tests/06-Functions/19-ProcInOutOverloadTests.cs`）验证过能读回：

```csharp
using System.Data;

// 显式 DbType：过程把入参 ×2
int doubled = db.Ado.Proc("smoke_inout_proc")
    .InOut("x", 5, DbType.Int32)
    .ExecuteWithOutput<int>("x");          // → 10

// 显式 DbType + size：字符串 OUT，长度不够会被截断或报错
string tagged = db.Ado.Proc("smoke_inout_proc")
    .InOut("s", "abc", DbType.String, 50)
    .ExecuteWithOutput<string>("s");       // → "[abc]"
```

**为什么这种要真库**：OUT 参数是否真的绑上，只有驱动说了算——`DbType` 写错时 SQL Server 会报「参数不是 OUTPUT 参数」，`FakeConnection` 桩永远不会发现。共享的 `InOutCore` 路径测过，不等于「这一条重载的参数真被声明成 OUT」。

```csharp
// Sql.Raw：在表达式链里嵌一段原样文本（逃生舱）
var q = db.From<Order>()
          .Where(x => Sql.Raw<bool>("dbo.Fn_Score(lot_no) > 5"))
          .Select(x => new { x.Id, x.Qty });
```

## ③ 五方言 SQL 对照

`Sql.Raw<T>(string fragment, ...)` 的片段**原样落地、库不解析**——这是证据库中本主题唯一有整句断言的形态。`db.Ado` 的 SQL 文本由调用方提供，框架不渲染、不改写，因此无整句对照。

C#: `db.From<TinyProbe>().Where(x => Sql.Raw<bool>("dbo.Fn_Score(lot_no) > 5")).Select(x => new { x.Id, x.LotNo }).ToRendered().Sql`

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no] AS [LotNo] FROM [dbo].[tiny] WHERE (dbo.Fn_Score(lot_no) > 5)` |
| PostgreSQL | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE (dbo.Fn_Score(lot_no) > 5)` |
| MySQL | ``SELECT `Id`, `lot_no` AS `LotNo` FROM `dbo`.`tiny` WHERE (dbo.Fn_Score(lot_no) > 5)`` |
| Oracle | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE (dbo.Fn_Score(lot_no) > 5)` |
| SQLite | `SELECT "Id", "lot_no" AS "LotNo" FROM "dbo"."tiny" WHERE (dbo.Fn_Score(lot_no) > 5)` |

**差异点评**：有参版 `@n` 在 Oracle 渲染成 `:n`，`@p0` 同理。`@pN`（框架参数）与 `@name`（Raw 自带命名参数）是两个命名空间，并存于同一条语句。`Raw` 不做转义与语法校验，注入风险由调用方承担。

## ④ 风险与构建期否决

- **存储过程的 TimeSpan 用中立 `DbType.Int64`**：不要给 `DbType.Time`。给 `DbType.Time` 时，PostgreSQL / Oracle 会抛一句指向 `[Column(StoreTimeSpanAsTime)]` 的报文——而存储过程没有那个特性入口，照着报文改也改不了。把时长按整数（ticks 或约定单位）传，过程体里再换算。
- **Oracle OUT / REF CURSOR 与 BindByName**：`OracleCommand.BindByName` 只在命令文本里确实出现**重复参数名**时才打开。全开会打乱按位置绑定的既有行为。存储过程的命令文本是过程名、不含占位符，所以仍按位置绑定；OUT / REF CURSOR 的方向声明单独按参数规格处理。
- **`ExecuteScalar<T>` 的空值**：`T` 是非空值类型而结果集第一格为 NULL 时构建期抛 `NotSupportedException`，`Feature="标量空值"`。要接受空值请用可空类型。
- **原生通道不审计**：`db.Ado.*` 的裸 SQL 不触发 `AuditValue`（框架不知道哪一列是哪一列），也不会经过 DML 的全表守卫。自己写 `WHERE` 并检查影响行数。
- **参数化是默认纪律**：`ExecuteSql` 的 `parameters` 用匿名对象或 `ParameterSpec[]`，不要字符串拼值。拼出来的值能在日志里搜到，恰恰说明参数化没生效。
- **逃生舱的代价**：`Sql.Raw` 和 `db.Ado` 都是「你写 SQL、你负责」的入口。它们绕开构建期守卫，也绕开跨方言语义修正（空串、分页、NULL 排序等），见第 35 章。

## ⑤ 验证与出处

- SQL 表格取证：`WaahDBL.Dialect.Tests/CrossDialect/31-P82RawFragmentTests.cs:80-122`（相对 `Sources/tests/`），五方言整句 `Assert.Equal`。
- 真库用例：`RealDb.Tests/25-Ado/` 下 `01-AdoHelperRealDbTests.cs`、`02-ParameterSpecRealDbTests.cs`、`03-LastInsertIdRealDbTests.cs`、`04-RefCursorRealDbTests.cs`、`05-DialectDifferenceRealDbTests.cs`、`06-HelperExtensionsTests.cs`、`07-ProcBuilderOutTests.cs`、`08-AdoAsyncTests.cs`；五引擎实跑（含 Oracle REF CURSOR）。
- 补测的真库用例：`RealDb.Tests/06-Functions/17-ProcCommandTimeoutTests.cs`（CommandTimeout 下传）、`19-ProcInOutOverloadTests.cs`（InOut 4 参读回 OUT 值）。
- 核心用例：`Core.Tests/NativeSqlTests.cs`、`Core.Tests/ProcCapabilityTests.cs`、`Core.Tests/ProcParameterDeclarationTests.cs`、`Core.Tests/AdoHelperTests.cs`。
- 源码：`Sources/WaahDBL/src/WaahDBL/Api/Ado.cs`（`ExecuteSql` / `ExecuteScalar<T>` / `ExecuteReader` / `ExecuteDataTable` / `ExecuteDataset` / `FillDataset` / `UpdateDataset` / `ExecuteXmlReader` / `CreateCommand` / `LastInsertId` / `Proc`）、`Api/ProcBuilder.cs`、`Dialect/IBindByNameDialect.cs`。相关决策：D189、D227、D307、P44。
