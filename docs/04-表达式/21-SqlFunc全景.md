# 21 Sql.Func 全景

> **一句话契约**：`Sql.Func.*` 是“一个能力一个名字”的跨方言函数入口——`Length` / `TrimEnd` / `TrimStart`（`Len` / `RTrim` / `LTrim` 旧名已删，设计取舍，项目记忆）；同一名字在五家用不同原生函数实现，边界语义不全一致。

## ① 一句话契约

你写一个能力名，渲染层按方言挑原生函数。多数函数只是引用符差异，少数在边界上不同——SQL Server 的 `LEN` 不数尾随空格、MySQL 的 `LENGTH` 按**字节**计，这两条是本页最值得记住的坑。

## ② C# 例子

Length（取自 `03-CrossDialectFunctionTests.cs:48-59`）：

```csharp
using WaahDBL;
using WaahDBL.Providers.SqlServer;

var options = new WaahDBLOptions { Dialect = new SqlServerDialect() };
using (var db = new WaahDBLContext(options))
{
    string sql = db.From<TinyProbe>()
        .Where(x => Sql.Func.Length(x.LotNo) > 5)
        .ToRendered().Sql;
}
```

Concat（NULL 当空串）：

```csharp
string sql = db.From<TinyProbe>()
    .Where(x => Sql.Func.Concat(x.LotNo, "X") == "L001X")
    .ToRendered().Sql;
```

Between / ExactEquals（精确相等用于尾随空格敏感的比对）：

```csharp
string sql = db.From<EqualityProbe>()
    .Where(x => Sql.Func.Between(x.Amount, 1m, 10m))
    .ToRendered().Sql;

string exact = db.From<EqualityProbe>()
    .Where(x => Sql.Func.ExactEquals(x.S, "abc"))
    .ToRendered().Sql;
```

NullIf（相等时为 NULL，否则原值）——投影与谓词两处都可用，五引擎真库测过：

```csharp
var rows = db.From<Person>()
    .Select(p => new
    {
        p.BusinessEntityId,
        Original = p.LastName,
        Masked = Sql.Func.NullIf(p.LastName, "Adams")   // 相等 → NULL
    })
    .ToList();

long count = db.From<Person>()
    .Where(p => Sql.Func.NullIf(p.LastName, "Adams") == null)
    .Count();
```

取模 `%` 用 C# 原生运算符即可，渲染层按方言翻译；要数据库原生取模函数才用 `Sql.Func.Mod`（两者在 Oracle 语义不同，见下文）：

```csharp
string sql = db.From<PpLotDetail>("o")
    .Select(x => new { M = x.Qty % 3 })          // C# 语义：符号随被除数
    .ToRendered().Sql;

string native = db.From<PpLotDetail>("o")
    .Select(x => new { M = Sql.Func.Mod(x.Qty, 3m) })  // 库原生：Oracle 走 FLOOR
    .ToRendered().Sql;
```

## ③ 五方言 SQL 对照

`Sql.Func.Length(x.LotNo) > 5`（五方言整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE (LEN([lot_no] + '\|') - 1) > @p0` |
| PostgreSQL | `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE LENGTH("lot_no") > @p0` |
| MySQL | ``SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE CHAR_LENGTH(`lot_no`) > @p0`` |
| Oracle | `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE LENGTH("lot_no") > :p0` |
| SQLite | `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE LENGTH("lot_no") > @p0` |

`Concat(x.LotNo, @p0) = @p1`（NULL 当空串，五方言整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id], [lot_no] FROM [dbo].[tiny] WHERE CONCAT([lot_no], @p0) = @p1` |
| PostgreSQL | `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE CONCAT("lot_no", @p0) = @p1` |
| MySQL | ``SELECT `Id`, `lot_no` FROM `dbo`.`tiny` WHERE CONCAT_WS('', `lot_no`, @p0) = @p1`` |
| Oracle | `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE CONCAT("lot_no", :p0) = :p1` |
| SQLite | `SELECT "Id", "lot_no" FROM "dbo"."tiny" WHERE (IFNULL("lot_no", '') \|\| IFNULL(@p0, '')) = @p1` |

`Between(x.Amount, @p0, @p1)`（五方言整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id] FROM [dbo].[f] WHERE [amt] BETWEEN @p0 AND @p1` |
| PostgreSQL | `SELECT "Id" FROM "dbo"."f" WHERE "amt" BETWEEN @p0 AND @p1` |
| MySQL | ``SELECT `Id` FROM `dbo`.`f` WHERE `amt` BETWEEN @p0 AND @p1`` |
| Oracle | `SELECT "Id" FROM "dbo"."f" WHERE "amt" BETWEEN :p0 AND :p1` |
| SQLite | `SELECT "Id" FROM "dbo"."f" WHERE "amt" BETWEEN @p0 AND @p1` |

`ExactEquals(x.S, @p0)`（精确相等，五方言整句）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id] FROM [dbo].[e] WHERE [s] COLLATE Latin1_General_BIN2 = @p0 COLLATE Latin1_General_BIN2 AND DATALENGTH([s]) = DATALENGTH(@p0)` |
| PostgreSQL | `SELECT "Id" FROM "dbo"."e" WHERE "s" = @p0` |
| MySQL | ``SELECT `Id` FROM `dbo`.`e` WHERE BINARY `s` = BINARY @p0`` |
| Oracle | `SELECT "Id" FROM "dbo"."e" WHERE "s" = :p0` |
| SQLite | `SELECT "Id" FROM "dbo"."e" WHERE "s" = @p0` |

**差异点评**：SQL Server 的 `LEN` 忽略尾随空格，所以用 `LEN([lot_no] + '|') - 1` 哨兵法；MySQL 的 `LENGTH` 按字节计，故改用 `CHAR_LENGTH`。`ExactEquals` 在 SQL Server 上既要 `COLLATE Latin1_General_BIN2` 又要 `DATALENGTH`（因为 T-SQL `=` 恒忽略尾随空格），其余四家原生 `=` 就够。Substring / 加号拼接 / COALESCE 也有五方言整句（`03` 号 :63-74 / :114-125 / :185-195），本页不重复铺开。

比较标记 `Sql.Gt` / `Gte` / `Lt` / `Lte`（`TinyProbe`，五方言实测整句，下表为 `Gt`）：

| 方言 | `ToRendered().Sql` |
|---|---|
| SQL Server | `SELECT [Id] FROM [dbo].[tiny] WHERE [Id] > @p0` |
| PostgreSQL | `SELECT "Id" FROM "dbo"."tiny" WHERE "Id" > @p0` |
| MySQL | ``SELECT `Id` FROM `dbo`.`tiny` WHERE `Id` > @p0`` |
| Oracle | `SELECT "Id" FROM "dbo"."tiny" WHERE "Id" > :p0` |
| SQLite | `SELECT "Id" FROM "dbo"."tiny" WHERE "Id" > @p0` |

★ 本表 SQL 为**实测渲染**（一次性探针调用 ToRendered()，非 Golden 断言，未入测试基线），逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md)

`Gte` / `Lt` / `Lte` 同形，只换运算符（`>=` / `<` / `<=`）。存在意义：C# 的 `string` 没有 `>=` 运算符，故提供标记函数。

## ④ 风险与构建期否决

- **静默错风险（首要看这一条）**：`Length` 在不同方言数的是不同东西——SQL Server 不算尾随空格、MySQL 的原生 `LENGTH` 按字节，所以库分别加了哨兵与换成 `CHAR_LENGTH`。若你改用 `Sql.Raw` 手写 `LEN(...)` / `LENGTH(...)`，这些补偿就全没了，字符数会错而且不报错。
- **静默错风险**：T-SQL 的 `=` 默认忽略尾随空格，`'abc'` 与 `'abc  '` 在 SQL Server 上相等；需要字节级精确比对时用 `ExactEquals`，不要自己拼 `=`。
- **构建期否决 / 边界**：子串下标的边界各家不同——`start=0` 五方言全否决，负数仅 SS / OR 放行，`length=0` 仅 SS / MY 放行（`66` 号 :46-140）；比较标记 `Gt/Gte/Lt/Lte` 的五方言整句见 ③（实测渲染，非 Golden）；`70` 号 :65-139 仍保留片段断言。
- **方言差异**：Oracle 参数前缀 `:pN`；`Concat` 的 NULL 语义靠各家不同手段兜住（SS/PG/OR `CONCAT`、MY `CONCAT_WS('', …)`、LT `IFNULL(...) || IFNULL(...)`）。
- **逃生舱 / 命名**：`Len` / `RTrim` / `LTrim` 旧名已删（设计取舍，项目记忆），统一用 `Length` / `TrimEnd` / `TrimStart`；确需方言原生怪招时用 `Sql.Raw<T>()`（见 [24 CASE / Cast / Sql.Raw](24-CASE-Cast-SqlRaw.md)），代价是跨方言语义要自己负责。

## ⑤ 验证与出处

- 整句 SQL：`WaahDBL.Dialect.Tests/CrossDialect/03-CrossDialectFunctionTests.cs:48-59`（Length）、`:96-107`（Concat）、`:63-74`（Substring）、`:114-125`（拼接）、`:185-195`（COALESCE）；`59-BetweenGoldenTests.cs:47-70`（Between）；`56-ExactStringEqualsTests.cs:75-87`（ExactEquals）。
- 比较标记：`Gt` 五方言整句为**实测渲染**（非 Golden、未入测试基线），调用链取自 `CrossDialect/70-ComparisonMarkerTests.cs:47-92`，逐条见 [39 实测渲染补全清单](../07-风险与边界/39-实测渲染补全清单.md) §2.10；`Gte/Lt/Lte` 同形只换运算符。其余片段 / 守卫：`66-…:46-140`（子串下标否决）、`57-…:198-510`（DbType 参数元数据断言，无 SQL）。
- 覆盖性质：以上均为**渲染 / 片段 / 守卫断言，未跨库实跑**；函数语义边界的真库行为不在这些文件里。
- 关联提案：`MyOrmDocs/02-Proposals/MyOrm-V62-CSharp-Render-Capability-Assessment.md`、`V62P1-StringConcat-Decision.md`；旧名删除为设计取舍（项目记忆）。

上一篇：[20 批量写 Bulk](../03-指南-写入/20-批量写Bulk.md) · 下一篇：[22 日期函数跨方言契约](22-日期函数跨方言契约.md)
