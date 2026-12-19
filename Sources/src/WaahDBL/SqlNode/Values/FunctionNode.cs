using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 标量函数调用节点（如 <c>COALESCE(a, b)</c>、<c>LEN(x)</c>、<c>ROUND(x, 2)</c>）。
    /// <para>
    /// <b>方言无关</b>：这里只存"函数族 + 参数"，具体函数名由 <c>IFunctionDialect</c> 在渲染期翻译
    /// （例如"长度"在 SQL Server 是 <c>LEN</c>、PG/MySQL 是 <c>LENGTH</c>、Oracle 是 <c>LENGTH</c>）。
    /// 核心包不允许出现任何具体函数名（D38）。
    /// </para>
    /// </summary>
    public sealed class FunctionNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Arguments != null)
            {
                for (int i = 0; i < Arguments.Count; i++)
                {
                    children.Add(Arguments[i]);
                }
            }


            return children;
        }

        /// <summary>函数族（方言无关的语义标识）。</summary>
        public SqlFunction Function { get; private set; }

        /// <summary>实参列表（有序）。</summary>
        public IList<SqlNodeBase> Arguments { get; private set; }

        /// <summary>
        /// 非表达式元数据实参（有序，可为空）。承载枚举常量这类"值不是数据、而是语义标记"的参数，
        /// 例如 <c>DateAdd(dt, n, DateUnit.Day)</c> 里的 <c>DateUnit.Day</c>——
        /// 它不该被参数化成 <c>@p</c>，而应由 provider 翻译成方言关键词（day/month/…）。
        /// </summary>
        public IList<object> MetaArguments { get; private set; }

        /// <summary>
        /// 构造函数调用节点。
        /// </summary>
        /// <param name="function">函数族。</param>
        /// <param name="arguments">实参列表。</param>
        public FunctionNode(SqlFunction function, IList<SqlNodeBase> arguments)
            : this(function, arguments, null)
        {
        }

        /// <summary>
        /// 构造函数调用节点（带元数据实参）。
        /// </summary>
        /// <param name="function">函数族。</param>
        /// <param name="arguments">实参列表。</param>
        /// <param name="metaArguments">非表达式元数据实参，可为 null。</param>
        public FunctionNode(SqlFunction function, IList<SqlNodeBase> arguments, IList<object> metaArguments)
        {
            Function = function;
            Arguments = arguments;
            MetaArguments = metaArguments;
        }
    }

    /// <summary>
    /// 标量函数族（方言无关语义标识，主计划 §4.14）。
    /// <para>
    /// 只收录"五库语义一致"的函数；语义有分歧（如空串处理）的项在渲染期按方言翻译时处理，
    /// 无法对齐的项不该进这个枚举——应走 <c>Sql.Raw&lt;T&gt;</c> 逃生舱。
    /// </para>
    /// </summary>
    public enum SqlFunction
    {
        /// <summary>COALESCE(a, b, …)：取第一个非 NULL。</summary>
        Coalesce,

        /// <summary>
        /// 行内最大值（D214）：GREATEST / 多参 <c>max()</c>。
        /// <para>
        /// <b>语义固定为 SQL 标准</b>：任一实参为 NULL ⇒ 结果 NULL。
        /// PostgreSQL 与 SQL Server 的原生函数<b>忽略 NULL</b>（全 NULL 才 NULL），
        /// 渲染期必须补守卫把语义扳回标准；MySQL / Oracle / SQLite 原生的就是标准语义。
        /// </para>
        /// </summary>
        Greatest,

        /// <summary>行内最小值（D214）：LEAST / 多参 <c>min()</c>。NULL 语义与 <see cref="Greatest"/> 一致。</summary>
        Least,

        /// <summary>
        /// <c>GROUPING(col)</c>（D222）：该列在本行是否被<b>聚合掉</b>（1 = 小计/总计行，0 = 明细行）。
        /// <para>
        /// <b>只有特定数据库支持</b>：SQL Server / PostgreSQL / MySQL / Oracle 支持，<b>SQLite 没有</b>
        /// （<c>no such function: GROUPING</c>，实机 3.41 实测）。
        /// </para>
        /// <para>
        /// 没有它，<c>ROLLUP</c> 的结果就是<b>有歧义</b>的：小计行里被折叠的列是 <c>NULL</c>，
        /// 而数据本身也可能是 <c>NULL</c>，两者不可区分 —— 所以 <c>Rollup</c> 与 <c>Grouping</c>
        /// 必须同时提供，否则是半成品。
        /// </para>
        /// </summary>
        Grouping,

        /// <summary>NULLIF(a, b)：相等返回 NULL，否则返回 a。</summary>
        NullIf,

        /// <summary>长度：LEN / LENGTH（字符数，非字节）。</summary>
        Length,

        /// <summary>转小写：LOWER。</summary>
        Lower,

        /// <summary>转大写：UPPER。</summary>
        Upper,

        /// <summary>去尾部空格：RTRIM。</summary>
        TrimEnd,

        /// <summary>去头部空格：LTRIM。</summary>
        TrimStart,

        /// <summary>取子串：SUBSTRING / SUBSTR。</summary>
        Substring,

        /// <summary>四舍五入：ROUND(x, n)。</summary>
        Round,

        /// <summary>绝对值：ABS。</summary>
        Abs,

        /// <summary>向上取整：CEILING / CEIL。</summary>
        Ceiling,

        /// <summary>向下取整：FLOOR。</summary>
        Floor,

        /// <summary>字符串连接（ANSI NULL 语义：任一为 NULL 则结果为 NULL）。</summary>
        Concat,

        // ── 字符串函数（主计划 §4.14.2 / §4.14.7）──

        /// <summary>去两端空格：TRIM（v9 §4.14.2）。</summary>
        Trim,

        /// <summary>取左 N 字符：LEFT / SUBSTR(x, 1, n)。</summary>
        Left,

        /// <summary>取右 N 字符：RIGHT / SUBSTR(x, -n)。</summary>
        Right,

        /// <summary>查找子串起始位置：CHARINDEX / POSITION / LOCATE / INSTR。返回 0 表示未找到。</summary>
        CharIndex,

        /// <summary>子串替换：REPLACE（v9 §4.14.2）。</summary>
        Replace,

        /// <summary>
        /// 反转字符串：<c>REVERSE(x)</c>。<b>五家全部可用</b>（D362/D363）。
        /// <para>
        /// ★ <b>三家原生、语义按字符</b>：PostgreSQL / MySQL 完全按字符（含 emoji 这类非 BMP 字符）；
        /// SQL Server 按 <b>UTF-16 码元</b> —— BMP 字符（含中文）不拆，<b>非 BMP 字符会被拆坏</b>（修不了）。
        /// </para>
        /// <para>
        /// ★ <b>Oracle 走展开</b>：原生 <c>REVERSE</c> 是<b>按字节</b>倒排
        /// （<c>REVERSE('abc中')</c> 得 <c>'���cba'</c>），改用
        /// <c>LISTAGG(SUBSTR(x, LEVEL, 1)) … CONNECT BY LEVEL &lt;= LENGTH(x)</c> 按字符拼接。
        /// 代价：行级递归 + <c>LISTAGG</c> 的 4000 字节上限。
        /// </para>
        /// <para>
        /// ★ <b>SQLite 走展开</b>：没有该函数，改用递归 CTE 逐字符累加（只取 <c>i = 0</c> 那行，
        /// 不依赖 <c>group_concat</c> 的拼接顺序）。代价：n 个字符生成 n+1 行递归。
        /// </para>
        /// <para>
        /// ★ 两条展开式都把<b>实参写两次</b>（量长度 + 逐字符取），所以实参里不允许
        /// <c>Sql.Raw</c> 片段（内容不可知，可能含 <c>RANDOM()</c>，重复求值会得到不同结果）。
        /// </para>
        /// </summary>
        Reverse,

        // ── 数学函数（主计划 §4.14.8）──

        /// <summary>幂：POWER(x, y)。</summary>
        Power,

        /// <summary>取模：MOD(a, b) / a % b。</summary>
        Mod,

        // ── 类型转换 / 格式化（主计划 §4.14.2）──

        /// <summary>类型转换：CAST(x AS T)。目标类型走 MetaArguments。</summary>
        Cast,

        /// <summary>日期格式化：CONVERT / TO_CHAR / DATE_FORMAT / strftime。格式串走 MetaArguments。</summary>
        FormatDate,

        // ── 日期时间函数（主计划 §4.14.6）──

        /// <summary>当前本地时间：NOW / SYSDATETIME / SYSDATE。</summary>
        Now,

        /// <summary>当前 UTC 时间：UTC_TIMESTAMP / SYSUTCDATETIME。</summary>
        UtcNow,

        /// <summary>加时间增量：DATEADD / DATE_ADD / dt + INTERVAL。</summary>
        DateAdd,

        /// <summary>时间差：DATEDIFF / TIMESTAMPDIFF / EXTRACT(EPOCH)。</summary>
        DateDiff,

        /// <summary>取时间部分：YEAR/MONTH/DAY / EXTRACT。</summary>
        DatePart,

        /// <summary>截断到单位：DATETRUNC / date_trunc / DATE。</summary>
        DateTrunc,

        /// <summary>当月最后一天：EOMONTH / LAST_DAY。</summary>
        EoMonth,

        /// <summary>
        /// 平方根：<c>SQRT</c>（五家同名同形）。
        /// <para>★ SQLite 需 3.35+ 且编译时开 <c>SQLITE_ENABLE_MATH_FUNCTIONS</c>（D338）。</para>
        /// </summary>
        Sqrt,

        /// <summary>自然指数：<c>EXP</c>（五家同名同形；SQLite 同上需编译开关）。</summary>
        Exp,

        /// <summary>
        /// 自然对数：<c>LOG</c>（五家同名同形；SQLite 同上需编译开关）。
        /// <para>
        /// ★ <b><c>Sql.Func.Log</c> 只提供单参重载</b>：带底数的形态五家语法不一致 ——
        /// SQL Server 是 <c>LOG(x, base)</c>、MySQL 是 <c>LOG(base, x)</c>（<b>参数顺序相反</b>）、
        /// PostgreSQL 是 <c>LOG(base, x)</c>、Oracle 是 <c>LOG(base, x)</c>。
        /// 与其在渲染层做顺序翻转（一处写反就是静默算错），不如让用户自己用
        /// <c>Log(x) / Log(base)</c> 表达。
        /// </para>
        /// </summary>
        Log,

        /// <summary>符号：<c>SIGN</c>（返回 -1 / 0 / 1；五家同名同形）。</summary>
        Sign,

        /// <summary>
        /// 数值截断（<b>朝零</b>，不是四舍五入）：<c>TRUNC(x[, n])</c>。
        /// <para>
        /// ★ <b>五家写法完全不同</b>（D339）：
        /// SQL Server <c>ROUND(x, n, 1)</c>（第三参非零 = 截断）、
        /// PostgreSQL / Oracle <c>TRUNC(x, n)</c>、
        /// MySQL <c>TRUNCATE(x, n)</c>、
        /// <b>SQLite 没有这个函数</b> ⇒ 展开成 <c>CAST(x*10^n AS INTEGER)/10^n</c>。
        /// </para>
        /// <para>
        /// ★ SQLite 的展开有两个边界：① <c>n</c> 必须是 <b>0–15 的整数字面量</b>
        /// （渲染期要算出 <c>10^n</c>，参数化的 n 做不到）；② 浮点乘法有精度边界
        /// （<c>0.29 * 100</c> 可能得 <c>28.999…</c>）—— 见 <c>Trunc</c> 的真库用例。
        /// </para>
        /// </summary>
        Trunc,

        /// <summary>
        /// 左填充到指定<b>字符</b>数：不足用 <c>pad</c> 循环补在左边，超过则<b>截断到前 n 个字符</b>。
        /// <para>
        /// ★ <b>五家三种写法</b>（D360）：
        /// PostgreSQL / MySQL / Oracle 有原生 <c>lpad(s, n, p)</c>；
        /// SQL Server 没有 ⇒ 展开成 <c>RIGHT(REPLICATE(p, n) + LEFT(s, n), n)</c>；
        /// SQLite 没有 ⇒ 展开成 <c>CASE … substr(replace(hex(zeroblob(n)), '00', p) || s, -n) … END</c>。
        /// </para>
        /// </summary>
        Lpad,

        /// <summary>
        /// 右填充到指定<b>字符</b>数（语义与 <see cref="Lpad"/> 对称）。
        /// <para>
        /// SQL Server 展开成 <c>LEFT(LEFT(s, n) + REPLICATE(p, n), n)</c>；
        /// SQLite 展开成 <c>CASE … substr(s || replace(hex(zeroblob(n)), '00', p), 1, n) … END</c>。
        /// </para>
        /// </summary>
        Rpad
    }
}
