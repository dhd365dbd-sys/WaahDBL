# 28 AOP 四类事件

> **一句话契约**：四个事件覆盖「改 SQL、看结果、逐列审计、一次操作汇总」；没有订阅者时框架不建包装对象、不读属性，开销为零。

## ① 一句话契约

`db.Aop` 暴露四个事件：`Executing`（执行前，可读可改 SQL）、`Executed`（执行后，耗时 / 行数 / 异常）、`AuditValue`（渲染期逐列值改写）、`OperationExecuted`（一次逻辑操作的多语句汇总）。前三个是命令级 / 值级，第四个是操作级；四类并存，互不替代。

## ② C# 例子

```csharp
using WaahDBL;

// ① 执行前：改写 SQL 文本（改写后真正执行的就是改过的文本）
db.Aop.Executing += (s, e) =>
{
    if (e.Kind == SqlStatementKind.Select)
        e.Sql = e.Sql + " /* traced */";
};

// ② 执行后：耗时 / 影响行数 / 异常
db.Aop.Executed += (s, e) =>
{
    if (!e.Succeeded)
        Log(e.Exception, e.Sql, e.Elapsed);
    else
        Log(e.RowsAffected, e.RowsRead, e.Elapsed);
};
```

```csharp
// ③ 值审计：渲染期逐列改写（这里是统一加租户前缀，不是溢出修正）
db.Aop.AuditValue += (s, e) =>
{
    if (e.Column.ColumnName == "tenant_note")
        e.NewValue = "T1:" + Convert.ToString(e.NewValue);
};

db.InsertInto<Order>().Values(new Order { TenantNote = "abc" }).Execute();
```

```csharp
// ④ 操作级：一次批量被拆成多条 SQL，只汇总一次
db.Aop.OperationExecuted += (s, e) =>
{
    Log(e.OperationId, e.DistinctSqlCount, e.Statements.Count,
        e.TotalRowsAffected, e.Elapsed, e.Exception);
};

db.Update<Order>().Set(x => x.Status, "X").Where(x => x.Qty > 0).Execute();
```

## ③ 方言行为对照

本节无整句渲染对照（多为连接层/行为语义），以行为与约束为准。

| 维度 | `Executing` | `Executed` | `AuditValue` | `OperationExecuted` |
|---|---|---|---|---|
| 触发时机 | 命令执行前 | 非查询在驱动返回后；查询在读器释放时 | 渲染期（生成 SQL 的那一刻） | 一次逻辑操作结束时（`using` 作用域汇总） |
| 能否改数据 | 可改 `Sql` | 只读 | 可改 `NewValue` | 只读 |
| 触发次数 | 每条命令一次 | 每条命令一次 | 每行 × 每列一次 | 一次操作一次（命令数 ≤ 1 时不发） |
| 覆盖范围 | 所有命令 | 所有命令 | 参数化写入路径 | 一次逻辑操作内的全部语句 |
| 无订阅者开销 | 不包装 `DbCommand` | 不包装 `DbCommand` | 不走值审计路径 | 不建作用域、不收集语句 |

**差异点评**：四类事件与方言无关——它们是执行层钩子，不改变 SQL 渲染。`OperationExecuted` 的汇总单位是「一次逻辑操作」而不是「一条 SQL」：批量更新被拆成 3 条 SQL 时，命令级事件仍各发一次，操作级只在最后发一次；命令数为 0 或 1 时操作级不发（1 条时与命令级信息完全重复）。`OperationId` / `StatementIndex` 给了命令级处理器把多条语句聚成一条审计的钥匙。不同 `WaahDBLContext` 的作用域彼此隔离。

## ④ 风险与构建期否决

- **异常原样上抛**：`Executing` / `AuditValue` 的处理器抛异常时，SQL 不会发出去。审计逻辑别在处理器里做会抛的 I/O，除非你确实想阻断这次写。
- **`AuditValue` 每个渲染周期都触发**：先 `ToRendered()` 再 `Execute()` 是两次渲染，审计回调走两遍。只订阅审计不会付命令装饰器的代价，但会拿到两次逐列回调。
- **覆盖范围有洞**：`AuditValue` 只覆盖走参数绑定的写入路径——`InsertInto<T>().Values(row)`、`Update<T>().Set(...)`、`Update<T>().Values(rows)`、`Upsert<T>().Values(entity)`。不覆盖 `Delete`（无值可审）、`INSERT INTO ... SELECT`（值是查询表达式）、驱动原生批量通道（`SqlBulkCopy` / `COPY` / `LOAD DATA`，没有逐值通道）、`db.Ado.*` 裸 SQL（框架不知道哪一列是哪一列）。需要全量审计时，这些路径要自己补。
- **改 SQL 的责任转移**：`Executing` 拿到的是最终文本，改它等于绕过构建期守卫。改过的 SQL 由调用方负责正确性与注入安全。
- **操作级计数 ≤ 1 不发事件**：别把「必须留一条审计」的指望放在 `OperationExecuted` 上——单语句场景请用命令级 `Executed`。
- **逃生舱**：想在某个操作内强制拿操作 id，用命令级事件读 `OperationId`；操作级作用域由 DML 框架内部开启，不提供公开的手动 Begin API。

## ⑤ 验证与出处

- 本节为执行层行为主题，无整句 Golden SQL；SQL 表格按规范改为行为对照表。
- 核心用例（相对 `Sources/tests/`）：`Core.Tests/AopTests.cs`、`Core.Tests/AopAuditTests.cs`、`Core.Tests/AopOperationTests.cs`、`Core.Tests/AopScopeIsolationTests.cs`、`Core.Tests/AopOperationCorrelationTests.cs`。
- 真库用例：`RealDb.Tests/26-Aop/01-AopRealDbTests.cs`、`RealDb.Tests/36-Audit/01-AuditBulkChannelTests.cs`、`02-UpsertAuditTests.cs`、`03-AuditRealDbTests.cs`；五引擎实跑。
- 源码：`Sources/WaahDBL/src/WaahDBL/Api/Aop.cs`（四个事件、`AopExecutingEventArgs` / `AopExecutedEventArgs` / `AopAuditValueEventArgs` / `AopOperationEventArgs`）。相关提案：V90。
