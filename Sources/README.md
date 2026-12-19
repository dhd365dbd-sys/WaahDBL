# WaahDBL 源码库

> 跨方言 ORM（SQL Server / PostgreSQL / MySQL / Oracle / SQLite）· 纯 C#
> 设计文档：`F:\AI Developer\WaahDBL\MyOrmDocs`（历史文档中 `MyOrm` = 本项目旧称；旧路径 `F:\OrmPlans` 已于 2026-10-29 迁移）
> 语言：**C# 6.0 语法**（LangVersion 6.0，用户拍板 D46）· TFM：net8.0 · 版本：0.1.0-dev

## 目录

```
WaahDBL.sln                    10 个工程
Directory.Build.props           全局编译属性（LangVersion 6.0 等，唯一出处）
Directory.Packages.props        中央包版本管理（CPM）
src/
  WaahDBL/                     ★ 核心包（0 驱动依赖、0 方言 if —— csproj 无 PackageReference）
    Api/ Validation/ Expressions/ SqlNode/ Dialect/ Metadata/ Execution/ Materialize/ Exceptions/
  WaahDBL.Provider.SqlServer|PostgreSql|MySql|Oracle|Sqlite/   5 方言包（统一模板 3~5 文件）
tests/
  WaahDBL.Core.Tests/          元数据 / 防线 / SqlNode 结构断言（不连库）
  WaahDBL.Dialect.Tests/       Golden SQL（ToRendered() 逐字符对比）+ 能力矩阵逐格断言
  WaahDBL.Integration.Tests/   SQLite 内存库端到端冒烟（零配置、默认就跑）
  WaahDBL.RealDb.Tests/        五引擎真库（SQL Server/PG/MySQL/Oracle/SQLite）；无 .realdb.env 时自动 Skip
```

> **不设独立 samples 工程**（D207 删除原 `samples/WaahDBL.Demo.Console`，2026-11-10 明确不再重开）：
> 那个 M1 验收脚本只走「单表 LIKE/IN/聚合 + 多表两形态」，既不覆盖 D1 之后的任何能力
> （CTE / 窗口 / Upsert / 批量 / `ValuesRaw` / 条件聚合 / `Greatest`…），也没有教学价值，
> 留着只会让人误以为「这就是标准用法」。
>
> **用法直接读测试**——它们同时是文档和回归防线，且比示例更全：
>
> | 想看什么 | 去哪 |
> |---|---|
> | 一个 API 在五方言各生成什么 SQL | `tests/WaahDBL.Dialect.Tests/CrossDialect/`（`*GoldenTests`、`67-ExtremumTests` …） |
> | 真实值级行为（NULL / 精度 / 排序 / 类型） | `tests/WaahDBL.RealDb.Tests/`：`00`–`36` 按语法面（`01-Select` / `06-Functions` …），`37`–`50` 按语义横切面（类型 / 整数 / 位运算 …），五引擎实跑 |
> | 构建期否决的报文长什么样 | 搜 `Assert.Throws<WaahDBL.NotSupportedException>`：报文含 Feature + 方言 + 为什么 + 两条出路 |
> | 端到端最小闭环（SQLite，零配置） | `tests/WaahDBL.Integration.Tests/SqliteDmlSmokeTests.cs` |
> | 链式 API 的完整形态 | `tests/WaahDBL.Core.Tests/`（结构断言，不依赖数据库） |

## 常用命令

```
dotnet build WaahDBL.sln       全量编译（0 警告 0 错误；`--no-incremental` 才是真全量）
dotnet test WaahDBL.sln        四层测试共 6,224 条（Core 931 / 方言 2,367 / 集成 82 / 真库 2,844）
                               真库那层需要仓库根 .realdb.env（模板 .realdb.env.example），缺省时自动 Skip
```

## 链上接口 = 六阶段

链式 API 的接口名回答的是「**你在哪一段**」，不是「你能调什么」。`db.From<T>()` 是链的起点，之后的每个接口对应一个阶段：

| 阶段 | 接口 | 名字读法 | 该段能做什么 |
|---|---|---|---|
| ① 表源 + 过滤 | `IFrom<T>` / `IFrom2..14` / `IFromWithSubQuery` | **来源**（链起点） | `Where` / JOIN / `GroupBy` / `Select` / `Lock`；后缀数字是**表数**，不是阶段 |
| ② 投影 | `IProjection<TResult>` | `Select` 之后 | `Distinct` / `OrderBy` / `Skip` / `Take` / `Page` / 终态 |
| ③ 分组 | `IGroupResult<…>` | `GroupBy` 之后 | 只暴露 `Having` / `Select` |
| ④ 集合运算 | `ISetQuery` | `Union` / `Intersect` / `Except` 之后 | 继续集合运算 / 排序 / 投影 |
| ⑤ 终态 | `ITerminal<T>` / `IMultiTerminal` | 执行并出值 | 单表投影后 / 多表未投影 |

> 六个名字里只有 `IFrom` 这一族是按「来源 / 元数」命名的（`IFrom2` 读作「两张表」，不读作「第二阶段」），其余五个名字本身就是阶段。改名会打断公共 API 与生成器，收益仅限「第一小时理解成本」，故 **D195 决定不改名**，用这张表补足。

## 两条铁律

1. **核心包 csproj 不允许出现 PackageReference**——只用 `System.Data.Common` 抽象；驱动锁在各自 Provider 包内。
2. **文件夹边界 = 六阶段管线边界**：`Api →(Expression)→ Expressions →(SqlNode)→ Dialect →(SQL文本)→ Execution/Materialize`，跨层传别的就是设计错误。

## 当前状态

- **10 个工程**（1 核心 + 5 方言 + 4 测试），公开 API 早已可用（D194 刚做过一次 API 收缩）；样例项目于 D207 删除。
- 测试基线：**6,224 绿**（Core 931 / 方言 2,367 / 集成 82 / 真库 2,844，五引擎实跑）；能力矩阵 51 项（含 D222 的 4 个分组元素能力位）。
- 已知缺口按「静默错 > 缺能力」排序，见 `MyOrmDocs/05-Checklists/Cross-Dialect-Semantics-Checklist.md` 与决策台账 `D1–D222`。

### 并发写：没有乐观锁，怎么用

本库**不提供**乐观锁 API（D206：6 个主流 ORM 的批量路径全部绕过乐观锁，而本库批量更新只有一条 `WHERE`，装不下「每行各自版本」）。两条可用路径：

```csharp
// ① 单行 CAS：版本列进 WHERE，版本自增同一条语句；返回 0 即冲突
int rows = db.Update<Order>()
    .Set(x => x.Qty, 5m)
    .Set(x => x.Version, x => x.Version + 1)
    .Where(x => x.Id == id && x.Version == oldVersion)
    .Execute();

if (rows == 0)
{
    // ⚠️ 0 有两种含义：版本冲突，或该行已被删除 —— 与 EF Core 的限制相同
    throw new InvalidOperationException("数据已被他人修改或已删除，请刷新后重试");
}

// ② 悲观锁：读出来就要改、且不在意吞吐（alias 要与 From 的别名一致）
List<Order> locked = db.From<Order>("o")
    .Lock("o", LockType.ForUpdate)      // 另有 ForUpdateNoWait / ForUpdateSkipLocked
    .Where(o => o.Id == id)
    .ToList();
```

批量场景只能逐行调用（`foreach`），因为「哪一行冲突」这个信息只有单行 SQL 才能给出。

