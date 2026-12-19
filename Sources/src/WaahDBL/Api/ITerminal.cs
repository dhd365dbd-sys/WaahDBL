using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;

namespace WaahDBL
{
    /// <summary>
    /// 查询链的终态方法（执行并出值 = 六阶段管线的⑤⑥）。
    /// <para>
    /// 与 FreeSql 的差异已在 V18 §2 说明：两家把终态方法直接摊在查询接口上，
    /// 这里拆成基础接口让 <see cref="IFrom{T}"/> 继承——形状等价，但链式调用
    /// <c>From&lt;T&gt;().Where(…).ToList()</c> 的返回类型仍能带终态方法。
    /// </para>
    /// <para>
    /// 同步方法全部保留，异步（<c>*Async</c>）为<b>增量</b>，只覆盖高频终态 —— 见文件末尾的「异步孪生」区块。
    /// </para>
    /// <para>
    /// ★ <b>异步在 SQLite 上没有真实收益</b>：它的驱动把 <c>*Async</c> 实现成「同步执行 +
    /// 一个已完成的 Task」，<c>await</c> 会同步阻塞调用线程。需要自查时读
    /// <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>。
    /// </para>
    /// </summary>
    /// <typeparam name="T">实体类型。</typeparam>
    public interface ITerminal<T>
    {
        /// <summary>
        /// 渲染出完整产物：SQL 文本 <b>加参数清单</b>，不执行。
        /// <para>
        /// ★ <b>渲染的唯一出口</b>（P31）。它既是调试出口（D40），也是 Golden 测试的基建——
        /// 后者是"SQL 构建期可见"这个卖点的副产品：SQL 对不对可以零依赖断言。
        /// </para>
        /// <para>
        /// 曾经另有 <c>ToRendered()</c> / <c>ToRenderedPretty()</c> 两个只交付文本的方法，已<b>退役</b>：
        /// 它们丢掉参数清单与投影绑定表（信息不全），而文本本身就在本产物的 <c>Sql</c> 里。
        /// 只要文本请写 <c>query.ToRendered().Sql</c> —— 同一份产物、零额外成本、不可能漂移。
        /// </para>
        /// <para>
        /// 调用方因此能拿到每个参数的名称、值、以及 <c>DbType</c>/<c>Size</c>/<c>Precision</c>/<c>Scale</c>，
        /// 无须回头去问表达式树或元数据。
        /// </para>
        /// <para>恒定单行——需要美化视图请用 <see cref="ToRenderedPretty"/>。</para>
        /// </summary>
        /// <returns>SQL 文本与参数清单的二元组。</returns>
        RenderedSql ToRendered();

        /// <summary>
        /// 渲染出<b>美化后</b>的完整产物：多行 SQL 文本加参数清单，不执行。
        /// <para>
        /// 与 <see cref="ToRendered"/> 的分工：<see cref="ToRendered"/> <b>恒定单行</b>
        /// （日志/复制/既有断言依赖），本方法才是"给人看"的出口——按 <c>WaahDBLOptions.Format</c>
        /// 的配置换行、缩进、列对齐。
        /// </para>
        /// <para>
        /// <b>默认就美化</b>：未配置 <c>Format</c>（或未开 <c>Format.Enabled</c>）时，本方法自动套
        /// 一份默认美化配置（宽度 100、4 空格缩进），不会退化成单行。给了 <c>Format</c> 则照单全收，
        /// 用于微调宽度、缩进、列数上限、括号形态等。
        /// </para>
        /// <para>SQL 被重排，而参数清单的内容与顺序完全相同（美化不产生、不吞掉任何参数）。</para>
        /// </summary>
        /// <returns>美化后的 SQL 文本与参数清单的二元组。</returns>
        RenderedSql ToRenderedPretty();

        /// <summary>执行并物化为实体列表。</summary>
        /// <returns>实体列表（无结果为空的列表）。</returns>
        List<T> ToList();

        /// <summary>
        /// <b>流式读取</b>（D236）：逐行产出结果，<b>不把整个结果集读进内存</b>。
        /// <para>
        /// <b>与 <see cref="ToList"/> 的唯一区别就是「缓冲 vs 流式」</b>：
        /// <c>ToList()</c> 先把全部行装进列表再返回（内存与行数成正比）；
        /// 本方法每读一行交出一行，任意时刻内存里只有当前行。
        /// 导出 / ETL / 报表这类「逐行处理、不回看」的场景用它，10 万行与 10 行的内存占用一样。
        /// </para>
        /// <para>
        /// <b>★ 语义（三条，与 EF Core / Dapper / FreeSql 一致）</b>：
        /// <list type="number">
        /// <item><b>执行推迟到枚举时</b>：<c>Stream()</c> 本身不发 SQL，<c>foreach</c> 第一次
        ///   <c>MoveNext</c> 才真正执行。请尽早枚举，避免「构造了却没跑」。</item>
        /// <item><b>枚举几次就执行几次</b>：第二次 <c>foreach</c> 会<b>再查一次库</b>（不是重放缓存）。
        ///   需要复用同一批数据，请自己 <c>ToList()</c>。这一点与 EF Core 的 <c>AsEnumerable()</c>
        ///   相同，与 NHibernate 的 <c>Enumerable()</c>（第二次直接抛）相反。</item>
        /// <item><b>渲染不推迟</b>：构建期守卫（分组投影、参数预算、方言能力…）在
        ///   <c>Stream()</c> <b>调用点</b>就跑完 —— 非法 SQL 立刻抛，不会拖到 <c>foreach</c> 里。
        ///   这是本库「构建期否决」铁律在本 API 上的落法，也是它与「纯惰性」的唯一差别。</item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>★ 连接占用</b>：枚举期间读器独占该 Context 的连接。在循环体里再发查询
        /// （<c>ToList</c> / <c>Count</c> / <c>Any</c> / <c>.Ado.*</c>）会抛
        /// <see cref="InvalidOperationException"/> 并给出三种改法，而不是让驱动抛
        /// 「已有打开的数据读取器」。<c>break</c> / 异常 / 正常读完都会自动释放读器。
        /// </para>
        /// <para>
        /// <b>★ 提前 break 是安全的</b>：迭代器里的 <c>using</c> 由编译器展开成 <c>try/finally</c>，
        /// 跳出循环即释放读器与命令，之后可继续使用同一个 Context。
        /// </para>
        /// <para>
        /// <b>异步孪生见 <see cref="StreamAsync"/></b>：手写 <c>IAsyncEnumerable&lt;T&gt;</c> 实现
        /// （C# 6 写不了 <c>async</c> 迭代器）。消费侧需要 C# 8 的 <c>await foreach</c>；
        /// C# 6 可以手写展开，形状见该方法的注释。
        /// </para>
        /// </summary>
        /// <returns>逐行产出的枚举；每次枚举都会重新执行一次查询。</returns>
        IEnumerable<T> Stream();

        /// <summary>
        /// <b>异步流式读取</b>（D237）—— <see cref="Stream"/> 的异步孪生。
        /// <para>
        /// <b>语义与 <see cref="Stream"/> 逐条相同</b>：渲染在调用点（构建期守卫立刻跑）、
        /// 执行推迟到首次 <c>MoveNextAsync</c>、枚举几次执行几次、读器独占连接。
        /// 区别是 <c>ReadAsync</c> 而非 <c>Read</c>。
        /// </para>
        /// <para>
        /// ★ <b>「不占线程」取决于驱动，不是本方法的承诺</b>：SQLite 的
        /// <c>Microsoft.Data.Sqlite</c> 把 <c>*Async</c> 实现成「同步执行 + 已完成 <c>Task</c>」
        /// （<c>SupportsTrueAsyncExecution = false</c>）—— 此时异步<b>只是 API 形状</b>，
        /// 取数仍阻塞调用线程。SQL Server / PostgreSQL / MySQL / Oracle 四家才是真异步。
        /// 这与库内其余异步 API 的口径一致（见 <c>Ado.*</c> 的 remarks）。
        /// </para>
        /// <para>
        /// ★ <b>消费方式取决于你的 C# 版本</b>：C# 8 及以上用 <c>await foreach</c>；
        /// C# 6 只能手写展开（本库测试就是这么写的）：
        /// <code>
        /// IAsyncEnumerator&lt;Order&gt; e = query.StreamAsync().GetAsyncEnumerator(CancellationToken.None);
        /// try { while (await e.MoveNextAsync()) { Use(e.Current); } }
        /// finally { await e.DisposeAsync(); }
        /// </code>
        /// 这两段在语义上完全等价 —— <c>await foreach</c> 编译出来就是这个形状。
        /// </para>
        /// <para>
        /// <b>★ 为什么是手写类而不是 <c>async</c> 迭代器</b>：<c>async IAsyncEnumerable&lt;T&gt;</c>
        /// 是 C# 8 语法，本库锁 C# 6。手写能力上完全等价，但读器释放 / 取消透传 /
        /// 异常路径释放这几件事从「编译器保证」变成「代码保证」——
        /// 所以实现里每条都有编号，且有一组用例逐条钉住（见 <c>AsyncStreamReadTests</c>）。
        /// </para>
        /// <para>
        /// <b>零分配快路径（D239）</b>：驱动同步完成时（<c>DataTableReader</c> 与多数真驱动的主路径），
        /// 每行<b>不分配 <c>Task</c></b>；只有真异步（网络等待）才分配。实测 1000 行
        /// <b>217.6 → 145.6 B/行</b>。细节见 <c>AsyncQueryStream</c> 的类型注释。
        /// </para>
        /// <para>
        /// ★ <b>这里传的令牌会与 <c>GetAsyncEnumerator</c> 收到的那个<b>合并</b></b>
        /// （任一取消即取消）。<b>为什么必须合并</b>：C# 8 的 <c>await foreach</c> 调
        /// <c>GetAsyncEnumerator</c> 时传的是 <see cref="CancellationToken.None"/> ——
        /// 不合并的话，<c>StreamAsync(ct)</c> 的 <c>ct</c> <b>永远不起作用</b>，
        /// 而且失败方式是「取消没发生」，静默无异常。
        /// 编译器生成的 async 迭代器由 <c>[EnumeratorCancellation]</c> 保证这件事，
        /// 手写就必须自己做（D237 的义务 ⑧；首版漏了，由变异测试 M14 抓出）。
        /// </para>
        /// </summary>
        /// <param name="cancellationToken">
        /// 取消令牌，<b>尽力而为</b>：每行开始前查一次、并透传给 <c>ExecuteReaderAsync</c> /
        /// <c>ReadAsync</c>，但<b>不保证立即中断已在执行的查询</b> —— 驱动可以忽略令牌
        /// （SQLite 的「异步」本来就是同步包装，见上），此时取消要等当前 IO 返回后才生效。
        /// 与 <c>GetAsyncEnumerator</c> 的令牌<b>合并</b>（任一取消即取消，见上）。
        /// </param>
        /// <returns>逐行异步产出的枚举；每次枚举都会重新执行一次查询。</returns>
        IAsyncEnumerable<T> StreamAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>执行并取第一行。无结果时抛。</summary>
        /// <returns>第一个实体。</returns>
        T First();

        /// <summary>执行并取第一行。无结果时返回 null。</summary>
        /// <returns>第一个实体，或 null。</returns>
        T FirstOrDefault();

        /// <summary>执行并取唯一一行。结果非 0/1 行时抛。</summary>
        /// <returns>唯一实体。</returns>
        T Single();

        /// <summary>执行并取唯一一行。0 行返回 null，多行抛。</summary>
        /// <returns>唯一实体，或 null。</returns>
        T SingleOrDefault();

        /// <summary>统计行数（渲染 <c>SELECT COUNT(*)</c>，不拉回数据）。</summary>
        /// <returns>行数。</returns>
        long Count();

        /// <summary>统计非 NULL 值个数（渲染 <c>SELECT COUNT(col)</c>）。</summary>
        /// <returns>行数。</returns>
        long Count(Expression<Func<T, object>> column);

        /// <summary>统计 DISTINCT 值个数（渲染 <c>SELECT COUNT(DISTINCT col)</c>）。</summary>
        /// <returns>去重后行数。</returns>
        long CountDistinct(Expression<Func<T, object>> column);

        /// <summary>求和（渲染 <c>SELECT SUM(col)</c>）。</summary>
        /// <returns>和。</returns>
        decimal Sum(Expression<Func<T, decimal>> column);

        /// <summary>去重求和（渲染 <c>SELECT SUM(DISTINCT col)</c>，主计划 §4.4/Q37，五库语法一致）。</summary>
        /// <returns>去重后的和。</returns>
        decimal SumDistinct(Expression<Func<T, decimal>> column);

        /// <summary>求均值（渲染 <c>SELECT AVG(col)</c>）。</summary>
        /// <remarks>
        /// <b>整型列会被自动提升为小数</b>（SQL Server 专属处理）：它的 <c>AVG</c> 返回<b>输入类型</b>，
        /// <c>AVG(int)</c> 直接截断（实测 <c>AVG(1,2)</c> = <c>1</c>，其余四家都是 1.5）。
        /// 所以当参数是<b>单个整型列</b>时，SQL Server 上会渲染成 <c>AVG(col * 1.0)</c>。
        /// <para>
        /// ⚠️ <b>只对「单个列」生效</b>：<c>Average(x =&gt; (decimal)(x.A + x.B))</c> 这类表达式
        /// 无法可靠推断源类型，SQL Server 上仍会截断 —— 请改用 <c>Sum(…) / Count()</c> 自己算，
        /// 或先 <c>ToList()</c> 在内存里求平均。
        /// </para>
        /// </remarks>
        /// <returns>均值。</returns>
        decimal Average(Expression<Func<T, decimal>> column);

        /// <summary>去重求均值（渲染 <c>SELECT AVG(DISTINCT col)</c>，主计划 §4.4/Q37，五库语法一致）。</summary>
        /// <returns>去重后的均值。</returns>
        decimal AvgDistinct(Expression<Func<T, decimal>> column);

        /// <summary>求最小（渲染 <c>SELECT MIN(col)</c>）。</summary>
        /// <returns>最小值。</returns>
        decimal Min(Expression<Func<T, decimal>> column);

        /// <summary>求最大（渲染 <c>SELECT MAX(col)</c>）。</summary>
        /// <returns>最大值。</returns>
        decimal Max(Expression<Func<T, decimal>> column);

        /// <summary>是否存在至少一行。</summary>
        /// <returns>存在返回 true。</returns>
        bool Any();

        /// <summary>是否所有行都满足谓词（渲染 <c>NOT EXISTS (… WHERE NOT 谓词)</c>，主计划 §4.1）。</summary>
        /// <param name="predicate">谓词。null 表示"所有行"（等价 <c>Count() == 0</c> 时才 false）。</param>
        /// <returns>全部满足返回 true。</returns>
        bool All(Expression<Func<T, bool>> predicate);

        /// <summary>
        /// 执行并按 <paramref name="keySelector"/> 建字典（同步版）。
        /// <para>
        /// <b>键重复时抛</b>（走 <c>Dictionary.Add</c>，与 LINQ 的 <c>Enumerable.ToDictionary</c> 一致）
        /// —— 不静默覆盖，否则「同一键出现两次」这种数据问题会被吞掉。
        /// </para>
        /// <para>
        /// ★ V90 补：此前只有 <see cref="ToDictionaryAsync{TKey}"/>，同步侧没有对应入口。
        /// 本类开头的设计原则写的是「<b>同步方法全部保留，异步为增量</b>」，而这条恰好反了
        /// （只加了异步）—— 属遗漏，不是取舍：绝大多数调用方是同步的，被迫
        /// <c>ToList().ToDictionary(…)</c> 自己写一遍。
        /// </para>
        /// </summary>
        /// <typeparam name="TKey">键类型。</typeparam>
        /// <param name="keySelector">键选择器。</param>
        /// <returns>键 → 实体字典。</returns>
        Dictionary<TKey, T> ToDictionary<TKey>(Expression<Func<T, TKey>> keySelector);

        /// <summary>
        /// 执行并取单个标量值（投影必须收敛为单值）。
        /// <para>
        /// <b>只取一行</b>：SQL 上显式限行（SQL Server <c>TOP (1)</c>、其余四家
        /// <c>LIMIT 1</c> / <c>FETCH FIRST 1 ROWS ONLY</c>）。所以语义是
        /// <b>「返回这一行的值」</b>，不是「断言结果只有一行」——
        /// 表里有多行不会抛（那是常态），要唯一性请用 <see cref="Single"/> /
        /// <see cref="SingleOrDefault"/>（它们读 2 行再判断）。
        /// </para>
        /// </summary>
        /// <typeparam name="TValue">标量类型。</typeparam>
        /// <param name="selector">单值投影。</param>
        /// <returns>标量值。</returns>
        TValue ToScalar<TValue>(Expression<Func<T, TValue>> selector);

        // ─────────────────────────── 异步孪生（主计划 §4.18） ───────────────────────────
        // 设计原则：不全量镜像——只给高频终态加 Task 版；低频终态（All/Single/Sum/Average/
        // Min/Max 及 Count(column) 族）保留同步。同步方法全部保留，异步为增量。
        //
        // ★★ SQLite 没有真正的异步（D166）：Microsoft.Data.Sqlite 的 ExecuteReaderAsync /
        //    ExecuteScalarAsync 等都是「同步执行 + 一个已完成的 Task」—— 文件型数据库没有
        //    网络往返可等，驱动如实如此。所以在 SQLite 上 await 下面任何一个方法，
        //    都会**同步阻塞调用线程**，只是写法看着异步。
        //
        //    本库不拦截、也不模拟假异步：拦截会让单机上位机程序（SQLite 的主场景）白写一套
        //    异步 API；把同步包成 Task.Run 伪装异步更糟 —— 那正是本库反对的静默降级。
        //    需要预先判断时查 DialectCapabilities.SupportsTrueAsyncExecution
        //    （SQLite 为 false，其余四家为 true），后果由调用方自行承担。

        /// <summary>异步执行并物化为实体列表。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程，见本区块开头的说明。</remarks>
        /// <param name="cancellationToken">取消令牌（默认 none）。</param>
        /// <returns>实体列表。</returns>
        Task<List<T>> ToListAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>异步取第一行。无结果时抛。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程，见本区块开头的说明。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>第一个实体。</returns>
        Task<T> FirstAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>异步取第一行。无结果时返回 null。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程，见本区块开头的说明。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>第一个实体，或 null。</returns>
        Task<T> FirstOrDefaultAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>异步取唯一一行。0 行返回 null，多行抛。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程，见本区块开头的说明。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>唯一实体，或 null。</returns>
        Task<T> SingleOrDefaultAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>异步统计行数（渲染 <c>SELECT COUNT(*)</c>）。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程，见本区块开头的说明。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>行数。</returns>
        Task<long> CountAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>异步判断是否存在至少一行。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程，见本区块开头的说明。</remarks>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>存在返回 true。</returns>
        Task<bool> AnyAsync(CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>异步执行并按主键物化为字典（重复键抛）。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程，见本区块开头的说明。</remarks>
        /// <typeparam name="TKey">键类型。</typeparam>
        /// <param name="keySelector">键选择器。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>键 → 实体字典。</returns>
        Task<Dictionary<TKey, T>> ToDictionaryAsync<TKey>(
            Expression<Func<T, TKey>> keySelector,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>异步执行并取单个标量值（只取一行，与同步版同一份行集定义）。</summary>
        /// <remarks>★ SQLite 上会同步阻塞线程，见本区块开头的说明。</remarks>
        /// <typeparam name="TValue">标量类型。</typeparam>
        /// <param name="selector">单值投影。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>标量值。</returns>
        Task<TValue> ToScalarAsync<TValue>(
            Expression<Func<T, TValue>> selector,
            CancellationToken cancellationToken = default(CancellationToken));
    }
}
