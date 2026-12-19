# 41 与 FreeSql / SqlSugar 的差距（能力面快照）

> **一句话契约**：这一页把 WaahDBL 与两款国产主流 ORM 的差距**分层列清**——哪些是「评估后明确不做」、
> 哪些是「取向不同」，哪些是「对方有、这边未见入口」。它不评高下，只帮你判断「换库要补什么」。

> 上一篇：[40 代码覆盖率快照](40-代码覆盖率快照.md)

---

## 一、证据口径（先读，否则会误判）

这张表混合了两类证据，可信度不同，**不许混着引用**：

| 来源 | 性质 | 怎么用 |
|---|---|---|
| FreeSql / SqlSugar 的能力 | **标称**：官网首页、NuGet README、社区文章（检索日 2026-11-21），**未实测** | 只能说「对方公开宣称有」，不能说「效果如何」 |
| WaahDBL 的能力 | **已核实**：本仓库 `src/` grep + 本手册已有契约卡/真库证据 | 可以说「有入口/无入口」，无入口的统一写「未见」，不写「不支持」 |

措辞纪律沿用 [契约卡规范](../00-约定/契约卡规范.md)：写「已实现/未实现」前要 grep；
本页一律写「**源码中未见对应入口**」或「**文档/测试中未见**」。
对方的能力若只是社区文章提到、官网 README 没写，本页标注「社区文章」。

---

## 二、硬差距：对方有、这边未见入口

| 能力族 | 对方（标称） | WaahDBL 侧核实 | 影响 |
|---|---|---|---|
| **数据库覆盖** | FreeSql 官网标称 28 种（含达梦、人大金仓、ClickHouse、DuckDB、TDengine）；SqlSugar 标称 20+（含 MongoDB、ClickHouse、OceanBase、GaussDB） | 5 种：SQL Server / PostgreSQL / MySQL / Oracle / SQLite（`PROJECT-MEMORY.md` §一） | 数量级差距；国产库、时序/列式/文档库场景需要另选方案 |
| **CodeFirst / DbFirst 自动同步** | 两家均标称自动建表、数据迁移、反向生成实体 | 有显式 DDL（`db.Ddl.*`，D364–D391，见 [42 DDL 概览](../03-指南-DDL/42-DDL概览.md)），但**不做自动迁移**：不比对「实体 vs 数据库现状」自动生成变更 | 结构变更由你显式声明、可预览、可审核；这条差距是刻意取舍，不是缺 DDL 能力 |
| **导航属性 / 级联 / 延迟加载** | FreeSql `Include`/`IncludeMany`、懒加载；SqlSugar `Includes`/`InsertNav`/`UpdateNav`/`DeleteNav` 多级导航 | 源码 grep `Include`（非 csproj 的 `Compile Include`）/ `LazyLoad` 无命中；Join 与派生表需显式写 | 一对多/多对多级联要手写 SQL 或多次查询 |
| **仓储 / UnitOfWork / DbContext** | 两家均标称 Repository、UnitOfWork、DbContext | 源码 grep `Repository` / `UnitOfWork` 无命中；只有短命 `WaahDBLContext` | 想要仓储分层得自建，不能用库内抽象 |
| **分表分库 / 多租户 / 跨库事务** | SqlSugar 标称 `SplitTable`、租户分库分表、跨库事务；FreeSql 标称 `AsTable`、分表分库 | 源码 grep `SplitTable` 无命中；有读写路由（`RoutingPolicyBase` 注释里出现 `TenantScope` 示例名，但那是路由 scope 命名，不是租户隔离能力）——见 [29 读写分离与路由](../05-进阶/29-读写分离与路由.md) | SaaS 分租户、大表拆分场景需要自己设计 |
| **低代码 / 动态建类 / JSON TO SQL** | SqlSugar 标称动态建类、动态建表、无实体 CRUD、JSON TO SQL | 源码中未见对应入口 | 与「会写 SQL 的开发者」目标用户错位；不算本项目的目标差距 |
| **AOT / 查询缓存** | FreeSql 标称首个 AOT ORM；SqlSugar 标称支持 AOT、有缓存 | `docs/` 与 `src/` 中未见 AOT 或缓存相关章节/用例 | 有此硬需求时不能只凭本手册判断，需自行验证 |
| **高级类型映射** | FreeSql 标称 PostgreSQL 数组等高级类型；SqlSugar 标称 ValueObject、鉴别器 | 有值转换器（[25 值转换器](../04-表达式/25-值转换器.md)），但未见专门的数组/JSON 字段查询入口 | 数组/JSON 列的操作需 `Sql.Raw` 或裸 SQL |

## 三、取向不同：不是「少了」，是「刻意换的」

| 维度 | FreeSql / SqlSugar | WaahDBL | 取舍依据 |
|---|---|---|---|
| 全局过滤（软删除/租户） | 两家均标称原生支持 | **明确否决**，见 [36 刻意不做的能力](36-刻意不做的能力.md) 与 `AGENTS.md §3.5`：渲染路径注入点超 50 个，漏一个就静默返回错数据 | 宁可每处显式写条件，也不给会静默漏掉的糖 |
| SQL 可见性 | 以「零 SQL / 自动生成」为卖点 | `ToRendered()` 返回的就是将执行的 SQL；做不到构建期抛 | 目标用户是会写 SQL 的人 |
| 数据库报错时机 | 以运行时报错为主 | 构建期否决带 Feature/方言/原因/两条出路，见 [34 构建期否决清单](34-构建期否决清单.md) | 避免静默降级 |
| Context 生命周期 | DbContext / 长生命周期仓储 | 短命、无跟踪 Context，见 [05 Context 生命周期](../02-指南-查询/05-Context生命周期与配置.md) | 不做 change tracking |
| 跨方言语义 | 以「功能覆盖广」为主 | 整数除法、`DateDiff` 朝零截断、NULL 排序、空串等都有明确契约与五库真库验证，见 [35 跨方言语义差异总表](35-跨方言语义差异总表.md) | 覆盖广度 vs 边界正确性 |
| 递归 CTE / 窗口帧 / GROUPING SETS | 本页未逐项核对对方支持情况 | 有形状守卫与五库验证（[13 CTE](../02-指南-查询/13-CTE与递归CTE.md)、[14 窗口函数](../02-指南-查询/14-窗口函数.md)、[11 GroupBy](../02-指南-查询/11-GroupBy-Having-聚合.md)） | 这是自证过的深度，不是「对标项」 |

## 四、这些不算差距（明确否决，已有论证）

下列项目在 [36 刻意不做的能力](36-刻意不做的能力.md) 里逐条给了语义理由与替代做法，**不要再当缺口报**：
`ANY/SOME/ALL`、`FROM (VALUES)`、`ARRAY_AGG`、命名窗口、`SELECT INTO`、数据修改型 CTE、`PIVOT/UNPIVOT`、
`DISTINCT ON`、`TOP PERCENT`、`ILIKE`、独立 `MERGE`/`ON CONFLICT` API、`OUTPUT INTO`、DML 提示、`GlobalFilter`。
其中 `Upsert<T>()` 在 SQL Server/Oracle 渲染成 `MERGE`、在 PG 渲染成 `ON CONFLICT`——**能力可达，只是入口不叫那个名字**。

## 五、要补什么、不补什么

1. **先分清是「差距」还是「目标不同」**。上表第二节是对方有、这边未见入口；第三节是同一件事的两种做法；
   第四节是论证过的否决。把第三节的东西当差距补，会破坏项目的核心承诺。
2. **真要补，按风险排序**：导航/级联 > 仓储/UoW > 分表分库 > AOT/缓存。前两项影响业务代码结构，后两项影响部署形态。
3. **补任何一项前先过 `AGENTS.md §0`**：能力位先于实现、五方言各有渲染器、真库用例覆盖支持的全部方言、
   变异验证「删掉守卫用例必须红」。拿不到红就标「待复现」，不要猜补丁。
4. **不要为「追平功能数」引入静默降级**。本项目宁可提供少而确定的 API，也不提供多但会悄悄改写语义的 API。

## 六、验证与出处

- 检索日期：2026-11-21。对方能力来自 FreeSql 官网首页 / NuGet README（`FreeSql 3.5.311` 等）、
  SqlSugar 官网 / Gitee 仓库 README 与社区文章；**这些是标称，本页未安装、未实测**。
- WaahDBL 侧核实方式：在 `src/WaahDBL/src/**/*.cs` 上 grep
  `Include|Repository|UnitOfWork|CodeFirst|DbFirst|QueryFilter|SplitTable|LazyLoad|Tenant`；
  命中的是 csproj 的 `Compile Include` 注释、`TenantScope` 路由命名示例、`Attributes.cs` 的「不做 CodeFirst」注释，
  以及 `UpsertBuilder` 的 `TenantId` 冲突键示例——**均非对应能力的实现**。
- 本页无 SQL 表格（竞品对比不涉及本项目渲染结果）；需要看实际 SQL 请回到各特性契约卡。
- 本页是**快照**：对方版本持续迭代，复核时以官网/仓库 README 为准；本页数字写「标称 + 检索日」，不作为能力承诺。

相关：[36 刻意不做的能力](36-刻意不做的能力.md) · [01 为什么是 WaahDBL](../01-入门/01-为什么是WaahDBL.md) · [40 代码覆盖率快照](40-代码覆盖率快照.md)
