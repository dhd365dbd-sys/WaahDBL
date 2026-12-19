# 33 API 速查

> 按类型分组的签名索引：找得到入口、确认参数形态。精确重载以源码为准；本文不推测重载。

## 约定

- 泛型入口都有 `where T : class`；`From<T1,T2>` 的后缀数字是表数。
- 异步方法统一带 `CancellationToken ct = default(CancellationToken)`，只标 `*Async` 名。
- 出处均在 `Sources/WaahDBL/src/WaahDBL/Api/`，少数在 `Dialect/`。

## WaahDBLContext

```csharp
new WaahDBLContext(WaahDBLOptions options);  TableSlot Table(string name, string alias = null)
IFrom<T> From<T>(string alias = null);  IFrom<T> From<T>(TableSlot slot)
IFrom<T1..T14> From<T1,T2>(string a1, string a2)  // …到十四表（MAX_ARITY = 14），另有 TableSlot 重载
InsertBuilder<T> InsertInto<T>();  InsertBuilder<T> InsertInto<T>(TableSlot target)
UpdateBuilder<T> Update<T>();  UpdateBuilder<T> Update<T>(TableSlot target)
DeleteBuilder<T> Delete<T>();  DeleteBuilder<T> Delete<T>(TableSlot target)
UpsertBuilder<T> Upsert<T>();  UpsertBuilder<T> Upsert<T>(TableSlot target)
int Truncate<T>(IdentityReset reset = IdentityReset.DialectDefault);  TempTableBuilder<T> TempTable<T>(string logicalName);  TempTable<T>()
int DropOrphanTempTables(TimeSpan olderThan);  Ado Ado { get; };  Aop Aop { get; }
WaahDBLTransaction BeginTransaction();  BeginTransaction(IsolationLevel level);  void Commit();  void Rollback()
void SavePoint(string name);  RollbackToSavepoint(string name);  ReleaseSavepoint(string name)
WaahDBLRoute UseMaster();  UseSlaver();  UseSlaver(string readerName);  void Dispose()
DdlApi Ddl { get; }  // D364–D391：建表/改表/索引/约束/外键/schema/内省；.Script 只生成不执行
```

> 完整多表重载见 `Api/WaahDBLContext.cs`，CTE 入口见 `Api/WaahDBLContext.Ctes.g.cs`。

## InsertBuilder<T>

```csharp
InsertBuilder<T> Columns(Expression<Func<T, object>> columns);  Values(T row);  Values(IEnumerable<T> rows)
InsertBuilder<T> ValuesRaw(Expression<Func<object>> row);  DefaultValues();  BatchSize(int batchSize)
RenderedSql ToRendered();  int Execute();  Task<int> ExecuteAsync(CancellationToken ct)
BulkResult ExecuteBulk(BulkConfig config);  ExecuteBulkInTransaction(BulkConfig config)
```

### IgnoreConflicts（D392）

```csharp
InsertBuilder<T> IgnoreConflicts();  // 无键冲突即跳过；与 DefaultValues()/ExecuteBulk* 互斥
```

## UpdateBuilder<T> / DeleteBuilder<T>

```csharp
// Update：Set 三形态
UpdateBuilder<T> Set<TMember>(Expression<Func<T, TMember>> column, TMember value)
UpdateBuilder<T> Set<TMember>(Expression<Func<T, TMember>> column, Expression<Func<T, TMember>> valueExpression)
UpdateBuilder<T> Set<TMember>(Expression<Func<T, TMember>> column)  // 仅声明列，配 Values(rows)
UpdateBuilder<T> Where(Expression<Func<T, bool>> p);  AllowAllRows();  Values(T row);  Values(IEnumerable<T> rows)
UpdateBuilder<T> BatchSize(int n);  BulkStrategy(DmlBulkStrategy s);  BulkThreshold(int threshold)
RenderedSql ToRendered();  int Execute()
// Delete：无 Set，其余同形：Where / AllowAllRows / Values / BatchSize / BulkStrategy / BulkThreshold / ToRendered / Execute
```

## UpsertBuilder<T>

```csharp
UpsertBuilder<T> Values(T entity);  Values(IEnumerable<T> entities);  From(IProjection<T> source)
UpsertBuilder<T> Columns(Expression<Func<T, object>> columns);  On(Expression<Func<T, object>> keys)
UpsertBuilder<T> WhenMatched(Expression<Func<T, T, T>> assignment);  DoNothing();  OnlyUpdateWhenChanged()
UpsertBuilder<T> Config(Action<UpsertConfig> configure);  UpsertResult Execute();  RenderedSql ToRendered()
```

## DdlApi（D364–D391）

```csharp
// 执行入口（同步 + 对应 *Async + 幂等 IfNotExists 变体）
void CreateTable<T>();  CreateTable(DdlTable t);
void DropTable<T>();  void SetTableSchema<T>(string schema);
// 只生成 SQL、不执行（D370）：与执行入口共用校验与渲染
db.Ddl.Script.CreateTable<T>();  // 同上各方法的脚本版
// 定义模型在 WaahDBL.Ddl：DdlTable / DdlColumn / DdlIndex / DdlForeignKey / DdlSequence …
```

> 完整签名与五方言 SQL 见 [42 DDL 概览](../03-指南-DDL/42-DDL概览.md)；精确重载以 `Api/DdlApi.cs` / `DdlScriptApi.cs` 为准。

## CteSet

```csharp
abstract class CteSet;  int Count { get; };  TableSlot this[string cteName, string alias] { get; }
```

> 装载 / 递归边界在 `CteSet1.cs`…`CteSet8.cs` 与 `Api/CteBody.cs`，随实体列数变化，见源码。

## TempTable<T>

```csharp
TempTableBuilder<T> Index(string name, Expression<Func<T, object>> column);  TempTable<T> Create();  CreateFrom<TResult>(IProjection<TResult> select)
string LogicalName { get; };  string MappedName { get; };  TableSlot Slot { get; };  TableSlot As(string alias)
TempTable<T> VerifyExists();  void Drop();  bool IsDropped { get; };  bool IsDropDeferred { get; };  void Dispose();  Task DisposeAsync()
```

> 句柄可隐式转 `TableSlot`。

## ProcBuilder

```csharp
ProcBuilder In(string name, object value);  In(string name, object value, DbType? dbType)
ProcBuilder Out<T>(string name);  Out<T>(string name, int size);  Out(string name, DbType dbType, int? size = null)
ProcBuilder InOut(string name, object value);  InOut(string name, object value, int size);  InOut(string name, object value, DbType dbType, int? size = null)
ProcBuilder CommandTimeout(int seconds);  List<T> Query<T>();  Query<T>(SqlMappingMode mode);  Query<T>(Func<DbDataReader, T> mapper)
int Execute();  T ExecuteWithOutput<T>();  ExecuteWithOutput<T>(string parameterName)
```

> 由 `db.Ado.Proc(name)` 创建；TimeSpan 传中立 `DbType.Int64`（第 30 章）。

## Ado

```csharp
int ExecuteSql(string sql, object parameters = null);  long LastInsertId();  ProcBuilder Proc(string name)
T ExecuteScalar<T>(string commandText, params ParameterSpec[] parameters);  ExecuteScalar(...)
DbDataReader ExecuteReader(string commandText, params ParameterSpec[] parameters)
DataTable ExecuteDataTable(string commandText, params ParameterSpec[] parameters);  DataSet ExecuteDataset(...)
void FillDataset(...);  int UpdateDataset(...);  XmlReader ExecuteXmlReader(string commandText, params ParameterSpec[] parameters)
DbCommand CreateCommand(string commandText, params ParameterSpec[] parameters)
```

> 各入口还有 `CommandType` / `commandTimeout` 重载与 `*Async` 版本，见 `Api/Ado.cs`。

## Sql / Sql.Func / Sql.Window

```csharp
// Sql
long Count(); Count<T>(T); CountDistinct<T>(T); CountIf(bool);  T Sum<T>(T); SumDistinct<T>(T); SumIf<T>(T,bool)
decimal Avg<T>(T); AvgIf<T>(T,bool);  T Min<T>(T); Max<T>(T); MinIf/MaxIf(...)
string StringAgg<T>(T, string sep, object sortKeys = null);  SimpleCaseBuilder<T> Case<T>(T);  SearchedCaseBuilder<T> CaseWhen<T>(bool, T)
SqlCastExpr Cast(object value);  T Raw<T>(string fragment, params ParamNode[] ps);  ParamNode Param(string name, object value);  T Default<T>()
object Rollup(params object[] c); Cube(...); GroupingSet(...)
// Sql.Func
T Coalesce<T>(T,T,params T[]); Greatest<T>(T,T,params T[]); Least<T>(T,T,params T[]); bool ExactEquals(string,string)
int Length(string); string Lower(string); Upper(string); Concat(string,string); Substring(string,int,int); Left/Right(string,int)
decimal Round(decimal,int); Abs(decimal); Ceiling(decimal); Floor(decimal);  T? SafeDivide<T>(T a,T b) where T:struct
DateTime Now(); UtcNow(); DateAdd(DateTime,int,DateUnit); DateTrunc(DateUnit,DateTime); int DateDiff(ElapsedUnit,DateTime,DateTime)
bool Gt<T>(T,T); Gte<T>(T,T); Lt<T>(T,T); Lte<T>(T,T)
// Sql.Window（分区/排序用匿名对象数组）
long RowNumber(object p,object o); Rank(...); DenseRank(...); Ntile(int n,object p,object o)
TCol Sum<TCol>(TCol,object p,object o); decimal Avg<TCol>(TCol,object p,object o); long Count(object p,object o)
TCol Lag<TCol>(TCol,int offset,TCol def,object p,object o); Lead<TCol>(...); FirstValue<TCol>(...); LastValue<TCol>(...)
double PercentRank(object p,object o); CumeDist(object p,object o)
SqlFrame CurrentRow; UnboundedPreceding; Preceding(int n); Following(int n); To(SqlFrame end)
```

> 每个窗口方法都有带 `SqlFrame` 的重载；`Sql.Frame.Rows/Range/Groups` 的边界入口见 `Api/Window.cs`。

## Aop

```csharp
event EventHandler<AopExecutingEventArgs> Executing     // e.Sql 可读可改
event EventHandler<AopExecutedEventArgs> Executed       // Elapsed / RowsAffected / Exception
event EventHandler<AopAuditValueEventArgs> AuditValue   // e.NewValue 可读可改
event EventHandler<AopOperationEventArgs> OperationExecuted
```

> 从 `db.Aop` 订阅；命令数 ≤ 1 时操作级不发事件。

## 配置与能力位

```csharp
// WaahDBLOptions
string ConnectionString; IDialect Dialect; string ProviderName; Func<string,DbConnection> ConnectionFactory
string ReadConnectionString; UnroutedBehavior OnUnrouted; RoutingPolicyBase RoutingPolicy
int MaxRoutedConnections; bool FallbackToPrimaryOnReadFailure; int CommandTimeout; SqlFormatOptions Format
bool AllowNonInnerJoinInMultiTableDml; bool CoerceFirstHopJoinToInnerInMultiTableDml
bool AllowStringAggOrderByDowngrade; UnsupportedUpsertBehavior UpsertBehavior; bool VerifyTempTableExistsOnUse
// DialectCapabilities（节选）
bool SupportsOutput; SupportsTruncate; SupportsFullJoin; SupportsRightJoin; SupportsReleaseSavepoint; SupportsForUpdate
```

> 能力位声明方言真实能力，守卫读它；改单例能力位只会把错误推迟到运行期。字段数以 `01-CapabilityMatrixTests.cs` 断言为准。

## 出处

`Api/` 下 `WaahDBLContext.cs`、`InsertBuilder.cs`、`UpdateDeleteBuilders.cs`、`UpsertBuilder.cs`、`CteSet.cs`、`TempTable.cs`、`ProcBuilder.cs`、`Ado.cs`、`Sql.cs`、`Window.cs`、`Aop.cs`、`WaahDBLOptions.cs`；`Dialect/DialectCapabilities.cs`。用法见第 26–32 章，否决报文见第 34 章。
