using System;
using System.Data;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// SQL 表达式工具入口（主计划 §4.13 / §4.14 / §4.16）。
    /// <para>
    /// <b>除 <see cref="Param(string, object)"/> 外，全部成员都是"表达式树标记"，不是可运行的方法</b>：它们只在 lambda 里被写下、
    /// 由表达式翻译器识别并转成 <c>SqlNode</c>，运行期一旦被真正调用会立即抛异常——
    /// 这能暴露"把 Sql.xxx 用在非表达式上下文"的误用。
    /// </para>
    /// <para>
    /// <see cref="Param(string, object)"/> 是<b>唯一例外</b>，它是<b>真工厂</b>而不是标记：翻译器在构建期求值
    /// <c>Sql.Raw&lt;T&gt;</c> 的实参时，会通过 <c>Expression.Lambda(...).Compile().DynamicInvoke()</c>
    /// <b>真正调用</b>它，靠它拿到参数载体。写成 <c>throw</c> 桩的话，整个参数位在第一步就死了。
    /// </para>
    /// </summary>
    public static partial class Sql
    {
        /// <summary>
        /// 标量函数库（COALESCE / LENGTH / ROUND / ABS …，见 <see cref="Sql.Func"/>）。
        /// </summary>
        public static class Func
        {
            /// <summary>取第一个非 NULL：<c>COALESCE(a, b, …)</c>。</summary>
            public static T Coalesce<T>(T first, T second, params T[] rest) { return Throw<T>(); }

            /// <summary>
            /// <b>行内最大值</b>（D214）：在同一行的若干列里取最大，<b>不是</b>跨行的聚合 <c>MAX</c>。
            /// <para>
            /// <b>NULL 语义：SQL 标准 —— 任一实参为 NULL，结果就是 NULL</b>（不是"忽略 NULL 取其余最大值"）。
            /// 真库实测（2026-11-10）两家偏离标准、三家符合：
            /// </para>
            /// <list type="bullet">
            /// <item><b>符合标准</b>：MySQL <c>GREATEST</c>、Oracle <c>GREATEST</c>、SQLite 多参 <c>max()</c>
            /// —— 原生直出；</item>
            /// <item><b>偏离标准</b>（忽略 NULL，全 NULL 才 NULL）：PostgreSQL、SQL Server 2022+
            /// —— 本库不跟随，渲染时补 NULL 守卫把语义扳回标准。</item>
            /// </list>
            /// <para>
            /// <b>为什么统一到标准而不是"忽略 NULL"</b>：① 三家原生就是标准，改造面最小；
            /// ② 忽略 NULL 会让 <c>Greatest(a, b)</c> 在 <c>a</c> 为 NULL 时<b>静默返回 b</b>——
            /// 一个看起来完全合理的值，却和"未知参与比较"的原意相反；
            /// ③ 要忽略 NULL 请自己写 <c>Sql.Func.Greatest(Sql.Func.Coalesce(x.A, 0), x.B)</c>，
            /// 意图留在代码里（缺省值取多少本来就是业务决定）。
            /// </para>
            /// <para>
            /// <b>要求</b>：至少两个实参（SQLite 单参 <c>max(x)</c> 是聚合函数、MySQL 单参直接报错）；
            /// 所有实参必须是<b>同一个类型</b> <typeparamref name="T"/> —— 混合类型在五家的比较规则不同
            /// （实测 <c>GREATEST(2, '10')</c>：MySQL / SQLite 得 <c>'2'</c>（按字符串比），其余得 <c>10</c>），
            /// 故用泛型把这种写法挡在编译期。
            /// </para>
            /// <para>
            /// <b>实参必须是「求值多次也同值」的表达式</b>（D217）：为了把 NULL 语义扳回标准，
            /// PostgreSQL 要套 NULL 守卫、SQL Server 要用比较链，两家的渲染都会<b>把实参写两次以上</b>。
            /// 列、常量、参数重复求值没有区别；但 <c>Sql.Raw</c> 片段的内容不可知（可能就是 <c>RANDOM()</c>），
            /// 重复求值会得到两个不同结果且<b>不报错</b>，因此在构建期直接否决 —— 五个方言统一判，
            /// 否则同一份代码会在 MySQL 上跑通、换到 PG 才被拒。
            /// （<c>Sql.Func.Now()</c> / <c>UtcNow()</c> 不受影响：它们在一条语句内是稳定的。）
            /// </para>
            /// <para>
            /// <b>字符串比较顺序随列的 collation</b>（与 <c>==</c> 同源）：实测 <c>Greatest("a", "B")</c>
            /// 在 SQL Server / PostgreSQL / MySQL 返回 <c>"B"</c>，在 Oracle / SQLite 返回 <c>"a"</c>。
            /// 要跨库一致请显式统一大小写（<c>Sql.Func.Upper</c>）后再比。
            /// </para>
            /// </summary>
            /// <typeparam name="T">实参类型（全部实参必须一致）。</typeparam>
            /// <param name="value1">第一个实参。</param>
            /// <param name="value2">第二个实参。</param>
            /// <param name="rest">更多实参（可省略）。</param>
            /// <returns>最大的那个实参。</returns>
            public static T Greatest<T>(T value1, T value2, params T[] rest) { return Throw<T>(); }

            /// <summary>
            /// <b>行内最小值</b>（D214）：与 <see cref="Greatest{T}"/> 完全对称，
            /// NULL 语义同样取 SQL 标准（任一实参为 NULL 则结果 NULL）。
            /// <para>
            /// 注意区分：本方法是<b>行内</b>取最小（同一行的几列之间），跨行取最小是聚合 <c>MIN</c>
            /// （链上的 <c>.Min(...)</c> 或 <c>Sql.Min(...)</c>）。
            /// </para>
            /// </summary>
            /// <typeparam name="T">实参类型（全部实参必须一致）。</typeparam>
            /// <param name="value1">第一个实参。</param>
            /// <param name="value2">第二个实参。</param>
            /// <param name="rest">更多实参（可省略）。</param>
            /// <returns>最小的那个实参。</returns>
            public static T Least<T>(T value1, T value2, params T[] rest) { return Throw<T>(); }

            /// <summary>
            /// <c>GROUPING(col)</c>（D222）：该列在本行是否被<b>聚合掉</b>
            /// —— 返回 <c>1</c> 表示小计/总计行，<c>0</c> 表示明细行。
            /// <para>
            /// <b>★ 只有部分数据库支持</b>（实机实测）：SQL Server ✓、PostgreSQL ✓、MySQL ✓、Oracle ✓、
            /// <b>SQLite ✗ 构建期否决</b>（<c>no such function: GROUPING</c>）。
            /// </para>
            /// <para>
            /// <b>为什么必须有它</b>：<c>ROLLUP</c> / <c>CUBE</c> / <c>GROUPING SETS</c> 的小计行里，
            /// 被折叠的列是 <c>NULL</c>；而数据本身也可能是 <c>NULL</c> —— 没有本函数，
            /// 两者<b>无法区分</b>，会把「数据缺失」当成「小计」或反之。所以它与 <see cref="Sql.Rollup"/>
            /// 是<b>一对</b>，单独用任一个都是半成品。
            /// </para>
            /// <para>
            /// <b>位置</b>：只能出现在 <c>Select</c> / <c>Having</c> / <c>OrderBy</c> 里；
            /// 写进 <c>Where</c> 或 JOIN 条件会被构建期否决（那两处 SQL 也不允许）。
            /// </para>
            /// <para>
            /// <b>实参</b>：必须是本次 <c>GroupBy</c> 里出现过的列，否则构建期否决。
            /// </para>
            /// </summary>
            /// <typeparam name="T">该列的 CLR 类型（只为让表达式树有类型，运行期不使用）。</typeparam>
            /// <param name="column">参与分组的列。</param>
            /// <returns>0 = 明细行；1 = 该列被聚合掉（小计/总计行）。</returns>
            public static int Grouping<T>(T column) { return Throw<int>(); }

            /// <summary>
            /// <b>精确字符串相等</b>（D190）：区分大小写、区分尾随空格，与 C# 的
            /// <c>string.Equals(a, b, StringComparison.Ordinal)</c> 等价。
            /// <para>
            /// <b>为什么需要它</b>：普通 <c>==</c> 走列的 collation —— SQL Server 默认
            /// 大小写不敏感且<b>忽略尾随空格</b>（<c>'abc' = 'abc '</c> 为真）、MySQL 默认大小写不敏感，
            /// 而 PostgreSQL / Oracle / SQLite 默认逐字节。真库实测（2026-11-09）：
            /// 同一句 <c>x.S == "abc"</c> 在五库分别命中 <b>1 / 2 / 3</b> 行，且没有任何提示。
            /// </para>
            /// <para>
            /// <b>不要用它替换所有 <c>==</c></b>：多数业务查询依赖库的大小写不敏感（用户名、邮箱），
            /// 换成精确比较会改变结果、也可能让索引失效。
            /// </para>
            /// <para>写法：PostgreSQL / Oracle / SQLite 直接 <c>=</c>（本就逐字节）；MySQL 两侧 <c>BINARY</c>；
            /// SQL Server 用 <c>COLLATE Latin1_General_BIN2</c> + <c>DATALENGTH</c> 相等。</para>
            /// <para>
            /// <b>两侧都会被重复引用</b>（D219）：SQL Server 的形态里两侧各出现两次（一次比较、一次量长度）。
            /// 因此实参不能含 <c>Sql.Raw</c>（构建期否决）—— 比较与量长度必须基于同一个值。
            /// </para>
            /// </summary>
            public static bool ExactEquals(string column, string value) { return Throw<bool>(); }

            /// <summary>相等返回 NULL，否则返回左值：<c>NULLIF(a, b)</c>。</summary>
            public static T NullIf<T>(T value, T compare) { return Throw<T>(); }

            /// <summary>区间判断（闭区间）：<c>expr BETWEEN low AND high</c>（主计划 §4.17.2）。</summary>
            public static bool Between<T>(T expression, T low, T high) { return Throw<bool>(); }

            /// <summary>
            /// 原生 LIKE（V39 §4）：模式<b>原样参数化</b> —— 不转义通配符、不加 <c>ESCAPE</c>。
            /// <para>
            /// 与 <c>Contains / StartsWith / EndsWith</c> 的分工：那三个把 <c>%</c> <c>_</c> 转义并补
            /// <c>ESCAPE</c>，适合「把用户输入当字面量」；本方法把通配符控制权交还程序员，
            /// 用来写 <c>%A_C%</c>、<c>SN%1__</c> 这类模式，同时仍是参数化（不必动用 <see cref="Sql.Raw"/>）。
            /// </para>
            /// </summary>
            /// <param name="value">被匹配的表达式（列）。</param>
            /// <param name="pattern">模式串，<c>%</c> / <c>_</c> 保持通配语义。</param>
            public static bool Like(string value, string pattern) { return Throw<bool>(); }

            /// <summary>字符串长度（字符数）：SQL Server <c>LEN</c>，其余 <c>LENGTH</c>，MySQL <c>CHAR_LENGTH</c>。
            /// <para>
            /// <b>本方法是「长度」的唯一名字</b>（D194）：<c>Len</c> 这个 SQL Server 写法是别名，已删除 ——
            /// 同一能力两个名字＝要求用户记住方言，而抹掉方言记忆正是本库的职责。
            /// </para>
            /// <para>
            /// <b>★ 一般不用显式写</b>：<c>x.Col.Length</c>（<b>string 列</b>）在翻译期会自动等价成
            /// 本方法（V81e），两条路产出<b>逐字节相同</b>的 SQL。
            /// 需要显式写的场合：接收者不是纯列（<c>x.Col.Substring(0,2).Length</c>）——
            /// 那种形态本库不猜，会构建期抛。
            /// </para>
            /// <para>
            /// ⚠️ <b>函数名五家不一致</b>：只有 SQL Server 叫 <c>LEN</c>；PostgreSQL / Oracle / SQLite 是
            /// <c>LENGTH</c>；<b>MySQL 必须 <c>CHAR_LENGTH</c></b>（它的 <c>LENGTH</c> 按<b>字节</b>数，
            /// 一个中文三字节 ⇒ 会给出三倍的长度）。本库按方言各译，不要手写函数名。
            /// </para>
            /// <para>
            /// <b>★ 尾随空格（D208）：五家已一致，等价 C# <c>String.Length</c></b>。
            /// SQL Server 的 <c>LEN</c> 本身<b>不数尾随空格</b>（<c>LEN('ab  ')</c> = 2，其余四家 = 4），
            /// 于是同一句代码在 SS 上会系统性少算 —— <c>CHAR(n)</c> 列被数据库补齐时尤其明显，
            /// 而这正是「校验字段宽度」最常踩的坑。本库在渲染层补成
            /// <c>(LEN(x + '|') - 1)</c>：接一个哨兵让尾随空格不再是「尾部」，再减掉哨兵；
            /// <c>NULL</c> 仍然是 <c>NULL</c>。
            /// </para>
            /// <para>
            /// ⚠️ 仍有一处<b>方言自身</b>的语义无法抹平：Oracle 列若是 <c>VARCHAR2(n BYTE)</c>，
            /// <c>LENGTH</c> 数的是<b>字节</b>而不是字符 —— 那取决于建表，不取决于本库；
            /// 需要字节数时请用 <c>Sql.Raw</c> 写 <c>DATALENGTH</c> / <c>LENGTHB</c>。
            /// </para>
            /// </summary>
            public static int Length(string value) { return Throw<int>(); }

            /// <summary>转小写：<c>LOWER</c>。</summary>
            public static string Lower(string value) { return Throw<string>(); }

            /// <summary>转大写：<c>UPPER</c>。</summary>
            public static string Upper(string value) { return Throw<string>(); }

            /// <summary>去尾部空格：<c>RTRIM</c>（D194：不再保留 <c>RTrim</c> 别名，一个能力只有一个名字）。</summary>
            public static string TrimEnd(string value) { return Throw<string>(); }

            /// <summary>去头部空格：<c>LTRIM</c>（D194：不再保留 <c>LTrim</c> 别名，一个能力只有一个名字）。</summary>
            public static string TrimStart(string value) { return Throw<string>(); }

            /// <summary>去两端空格：<c>TRIM</c>（主计划 §4.14.2）。</summary>
            public static string Trim(string value) { return Throw<string>(); }

            /// <summary>
            /// 取子串：<c>SUBSTRING(s, startOneBased, length)</c>，<b>起点 1 起算</b>（SQL 原生语义）。
            /// <para>
            /// ⚠️ <b>与 C# <c>String.Substring</c> 不同</b>：C# 是 <b>0 起算</b>，所以
            /// <c>"ABCDEF".Substring(1, 3)</c> 得 <c>"BCD"</c>，而本方法 <c>Substring("ABCDEF", 1, 3)</c>
            /// 得 <c>"ABC"</c>。参数名带 <c>OneBased</c> 就是为了让这个差异写在调用处，而不是留给记忆。
            /// </para>
            /// <para>
            /// <b>★ 起点 / 长度小于 1 会被构建期否决</b>（D211）：真库实测 <c>start = 0</c> 在五家
            /// <b>给出三种不同结果</b> —— MySQL <c>''</c>、Oracle <c>'ABC'</c>、SQLite / PG <c>'AB'</c>；
            /// 负数更乱（三家 <c>'F'</c>、PG <c>'A'</c>）。<c>length = 0</c> 也不一致（Oracle 给 <c>NULL</c>，
            /// 其余给 <c>''</c>）。这类「同一个调用、五家不同值」不靠文档兜，直接拦。
            /// 起点/长度来自<b>列或参数</b>时无法在构建期得知，照常放行。
            /// </para>
            /// <para>
            /// 要空串请直接写 <c>""</c>；要「从某处到结尾」请显式算长度（本库不提供
            /// <c>Substring(s, start)</c> 两参重载：它在五家的「省略长度」语义也不一致）。
            /// </para>
            /// </summary>
            /// <param name="value">源字符串。</param>
            /// <param name="startOneBased">起点（<b>1 起算</b>；小于 1 构建期否决）。</param>
            /// <param name="length">取多少字符（小于 1 构建期否决）。</param>
            public static string Substring(string value, int startOneBased, int length) { return Throw<string>(); }

            /// <summary>取左 N 字符：<c>LEFT / SUBSTR(x, 1, n)</c>（主计划 §4.14.7）。</summary>
            public static string Left(string value, int length) { return Throw<string>(); }

            /// <summary>取右 N 字符：<c>RIGHT / SUBSTR(x, -n)</c>（主计划 §4.14.7）。</summary>
            public static string Right(string value, int length) { return Throw<string>(); }

            /// <summary>查找子串位置（1 起算，未找到返回 0）：<c>CHARINDEX / POSITION / LOCATE / INSTR</c>（主计划 §4.14.7）。参数顺序统一 (needle, haystack)。</summary>
            public static int CharIndex(string needle, string value) { return Throw<int>(); }

        /// <summary>子串替换：<c>REPLACE(x, from, to)</c>（主计划 §4.14.2）。</summary>
        public static string Replace(string value, string oldValue, string newValue) { return Throw<string>(); }

        /// <summary>
        /// 反转字符串：<c>REVERSE(x)</c>，例如 <c>"abc"</c> → <c>"cba"</c>。<b>五家全部可用</b>（D362/D363）。
        /// <para>
        /// ★ <b>三家原生</b>：PostgreSQL / MySQL 按<b>字符</b>倒排（emoji 也不拆）；
        /// SQL Server 按 <b>UTF-16 码元</b>倒排 —— 中文这类 BMP 字符没问题，
        /// <b>非 BMP 字符（emoji）会被拆成两个孤立代理</b>。这是它函数的固有限制，
        /// 修不了；那类数据请在 C# 侧反转（真库用例把这条差异钉住了）。
        /// </para>
        /// <para>
        /// ★ <b>Oracle 是展开式</b>：它原生的 <c>REVERSE</c> 按<b>字节</b>倒排
        /// （<c>REVERSE('abc中')</c> 实测得 <c>'���cba'</c>，中文乱码），不能用。
        /// 本库渲染成 <c>(SELECT LISTAGG(SUBSTR(x, LEVEL, 1)) WITHIN GROUP (ORDER BY LEVEL DESC) FROM dual CONNECT BY LEVEL &lt;= LENGTH(x))</c>
        /// —— 按<b>字符</b>反转，中文与 emoji 都完整。
        /// <b>代价两点</b>：① <b>行级递归</b>（每行一次层级查询，大结果集明显变慢）；
        /// ② <c>LISTAGG</c> 上限 <b>4000 字节</b>，超长会抛 <c>ORA-01489</c>。
        /// </para>
        /// <para>
        /// ★ <b>SQLite 是展开式</b>：它没有 <c>REVERSE</c>，本库渲染成递归 CTE
        /// （<c>WITH RECURSIVE … SELECT i - 1, acc || SUBSTR(x, i, 1) …</c>）逐字符累加，按<b>字符</b>反转。
        /// <b>代价</b>：n 个字符要生成 n+1 行递归，长串会慢。
        /// ★ 刻意不用 <c>group_concat</c>：它的拼接顺序没有 <c>ORDER BY</c> 保证（聚合 ORDER BY 要 3.44+）。
        /// </para>
        /// <para>
        /// ★ <b>NULL 进 NULL 出</b>（五家一致，包括两条展开式）。
        /// 注意 <b>Oracle 没有空字符串</b>（<c>''</c> 就是 <c>NULL</c>，D185），
        /// 所以在那里 <c>Reverse("")</c> 得 <c>NULL</c> 而不是 <c>''</c> —— 那是 Oracle 的既有语义，与反转无关。
        /// </para>
        /// <para>
        /// ★ 尾随空格<b>不会</b>被吃掉：<c>Reverse("ab  ")</c> = <c>"  ba"</c>
        /// （真库用例钉住了这一条，因为它正是「顺手加 <c>RTRIM</c> 清洗」会踩的坑）。
        /// </para>
        /// </summary>
        /// <param name="value">源字符串（<c>null</c> 进 <c>null</c> 出）。</param>
        public static string Reverse(string value) { return Throw<string>(); }

        /// <summary>
        /// 左填充到 <paramref name="length"/> 个字符：不够用 <paramref name="pad"/> 循环补在左边，
        /// <b>超过则截断到前 N 个字符</b>（不是保留尾部）。
        /// <para>
        /// ★ <b>SQL Server / SQLite 没有原生函数</b>（D360），本库在渲染期展开；
        /// 五家结果一致，真库用例分别钉住「补齐 / 截断 / 多字符填充串 / 尾随空格」四种情况。
        /// </para>
        /// <para>
        /// ★ 与 <c>Left</c>/<c>Right</c> 的关系：<c>Lpad(x, n, " ")</c> 在 <c>len(x) ≥ n</c> 时就等于
        /// <c>Left(x, n)</c> —— 所以它的「截断」方向必须是<b>保留前 N 个</b>，两边不能各写一套。
        /// </para>
        /// </summary>
        /// <param name="value">源字符串（<c>null</c> 进 <c>null</c> 出）。</param>
        /// <param name="length">目标字符数。</param>
        /// <param name="pad">填充串（按字符循环，可多字符）。</param>
        public static string Lpad(string value, int length, string pad) { return Throw<string>(); }

        /// <summary>
        /// 右填充到 <paramref name="length"/> 个字符（语义与 <see cref="Lpad"/> 对称：
        /// 不够补在右边，超过则截断到前 N 个字符）。
        /// </summary>
        /// <param name="value">源字符串（<c>null</c> 进 <c>null</c> 出）。</param>
        /// <param name="length">目标字符数。</param>
        /// <param name="pad">填充串（按字符循环，可多字符）。</param>
        public static string Rpad(string value, int length, string pad) { return Throw<string>(); }

            /// <summary>四舍五入：<c>ROUND(x, digits)</c>。</summary>
            public static decimal Round(decimal value, int digits) { return Throw<decimal>(); }

            /// <summary>绝对值：<c>ABS(x)</c>。</summary>
            public static decimal Abs(decimal value) { return Throw<decimal>(); }

        /// <summary>
        /// 平方根：<c>SQRT(x)</c>（D338）。
        /// <para>★ SQLite 需 3.35+ 且编译时开 <c>SQLITE_ENABLE_MATH_FUNCTIONS</c> ——
        /// 不满足时由 <c>SupportsMathFunctions</c> 能力位在构建期拒绝。</para>
        /// </summary>
        public static decimal Sqrt(decimal value) { return Throw<decimal>(); }

        /// <summary>自然指数：<c>EXP(x)</c>（D338；SQLite 同上需编译开关）。</summary>
        public static decimal Exp(decimal value) { return Throw<decimal>(); }

        /// <summary>
        /// 自然对数：<c>LOG(x)</c>（D338；SQLite 同上需编译开关）。
        /// <para>
        /// ★ <b>只提供单参</b>：带底数的形态五家参数顺序不一致
        /// （SQL Server 是 <c>LOG(x, base)</c>，MySQL / PG / Oracle 是 <c>LOG(base, x)</c>）——
        /// 在渲染层做翻转，一处写反就是静默算错。要换底请写 <c>Log(x) / Log(b)</c>。
        /// </para>
        /// </summary>
        public static decimal Log(decimal value) { return Throw<decimal>(); }

        /// <summary>符号：<c>SIGN(x)</c>，返回 -1 / 0 / 1（D338）。</summary>
        public static int Sign(decimal value) { return Throw<int>(); }

        /// <summary>
        /// 数值截断到整数（<b>朝零</b>，不是四舍五入）：<c>TRUNC(x)</c>（D339）。
        /// <para>
        /// <c>Trunc(-1.9m) == -1</c>，而 <c>Round(-1.9m) == -2</c> —— 两者在负数上分岔。
        /// </para>
        /// </summary>
        public static decimal Trunc(decimal value) { return Throw<decimal>(); }

        /// <summary>
        /// 截断到 <paramref name="digits"/> 位小数（<b>朝零</b>）：<c>TRUNC(x, n)</c>（D339）。
        /// <para>
        /// ⚠️ <paramref name="digits"/> 必须是<b>编译期常量</b>（0–15）：SQLite 的实现要在
        /// 渲染期算出 <c>10^n</c>，参数化的位数表达不出来（会构建期抛）。
        /// </para>
        /// </summary>
        public static decimal Trunc(decimal value, int digits) { return Throw<decimal>(); }

            /// <summary>向上取整：<c>CEILING / CEIL(x)</c>。</summary>
            public static decimal Ceiling(decimal value) { return Throw<decimal>(); }

            /// <summary>向下取整：<c>FLOOR(x)</c>。</summary>
            public static decimal Floor(decimal value) { return Throw<decimal>(); }

            /// <summary>
            /// <b>安全除法</b>：除数为 0 时返回 <c>NULL</c>，五方言一致（D203）。
            /// <para>
            /// <b>为什么需要它</b>：<c>a / b</c> 的除零行为<b>五家分裂</b>（真库实测 2026-11-09）：
            /// SQL Server 抛 <c>Divide by zero error</c>、PostgreSQL 抛 <c>22012</c>、
            /// Oracle 抛 <c>ORA-01476</c>，而 <b>MySQL / SQLite 返回 NULL</b> ——
            /// 后者落到非空成员上时，报的是「NULL 装不进 decimal」，指不到「你除零了」。
            /// 同一份代码换库就从「报错」变成「读出 NULL」，属于本库要消灭的那类静默分歧。
            /// </para>
            /// <para>
            /// <b>渲染</b>：<c>a / NULLIF(b, 0)</c> —— 五家都有 <c>NULLIF</c>，且实测都返回 NULL。
            /// 整数整除仍走 D186 的截断语义（MySQL / Oracle 会包 <c>TRUNC</c>）。
            /// </para>
            /// <para>
            /// <b>返回值是可空的</b>（<c>T?</c>）：除零真的会发生，声明成非空就只是把 NULL
            /// 推到物化期再炸一次。要「除零给个兜底值」用三参重载
            /// <see cref="SafeDivide{T}(T, T, T)"/>，它返回非空。
            /// </para>
            /// <para>
            /// <b>分母会被重复引用</b>（D219）：渲染成 <c>a / NULLIF(b, 0)</c>，
            /// <c>b</c> 出现两次 —— 一次在除号右边、一次在 <c>NULLIF</c> 里。
            /// 因此分母必须是「求值多次也同值」的表达式；含 <c>Sql.Raw</c> 的实参在<b>构建期</b>就被拒
            /// （否则除零检查与实际除法可能不是同一个值 —— 轻则算错，重则直接除零）。
            /// </para>
            /// <para>
            /// ⚠️ 两个操作数必须<b>同类型</b>（<c>decimal</c> 与 <c>0m</c>，不能写 <c>0</c>）——
            /// 泛型推断不会替你跨类型提升，跨类型请先显式转换。
            /// </para>
            /// </summary>
            /// <typeparam name="T">操作数类型（数值结构体）。</typeparam>
            /// <param name="numerator">被除数。</param>
            /// <param name="denominator">除数（为 0 时结果为 NULL）。</param>
            /// <returns>商；除数为 0 时为 <c>null</c>。</returns>
            public static T? SafeDivide<T>(T numerator, T denominator) where T : struct { return Throw<T?>(); }

            /// <summary>
            /// <b>安全除法（带兜底）</b>：除数为 0 时返回 <paramref name="fallback"/>（D203）。
            /// <para>
            /// 渲染为 <c>COALESCE(a / NULLIF(b, 0), fallback)</c>，返回<b>非空</b> <typeparamref name="T"/>。
            /// 适合「报表里除零显示 0」这类明确给了替代值的场景；
            /// 没有合适替代值就用两参重载让它如实返回 NULL。
            /// </para>
            /// <para>
            /// ⚠️ <paramref name="fallback"/> 是<b>值</b>不是表达式标记：传 <c>0m</c> 就是参数 0。
            /// 要兜一个列值请显式写 <c>Sql.Func.Coalesce(a / Sql.Func.NullIf(b, 0m), x.Other)</c>。
            /// </para>
            /// </summary>
            /// <typeparam name="T">操作数类型（数值结构体）。</typeparam>
            /// <param name="numerator">被除数。</param>
            /// <param name="denominator">除数（为 0 时取 <paramref name="fallback"/>）。</param>
            /// <param name="fallback">除零时的返回值。</param>
            /// <returns>商，或 <paramref name="fallback"/>。</returns>
            public static T SafeDivide<T>(T numerator, T denominator, T fallback) where T : struct { return Throw<T>(); }

            /// <summary>字符串连接：<c>CONCAT / ||</c>。
            /// <para>
            /// <b>★ 一般不用显式写本方法</b>：C# 的 <c>+</c> 拼接（<c>x.LotNo + "-" + x.Barcode</c>）
            /// 在翻译期就会被识别（<c>Add</c> 节点的 <c>Method</c> 是 <c>String.Concat</c>，
            /// 或结果静态类型是 <c>string</c>）并<b>自动</b>译成本函数 ——
            /// 因为 SQL 的 <c>+</c> 是<b>数值加法</b>：只有 SQL Server 恰好也当拼接，
            /// PostgreSQL 报 <c>42883: operator does not exist: text + unknown</c>、
            /// Oracle 报 <c>ORA-01722</c>，<b>MySQL / SQLite 静默算出 0</b>（不报错、结果错）。
            /// 写 <c>+</c> 和写本方法产出的 SQL <b>完全一致</b>。
            /// </para>
            /// <para>
            /// 需要显式写本方法的场合：① 想在 <c>Sql.Raw</c> 里拼接（原生片段不被翻译，见坏例）；
            /// ② 想表达「按函数语义拼」而不是「按运算符语义拼」时，读代码的人看得更明白。
            /// </para>
            /// <para>
            /// 本方法<b>只有 arity 2</b>，多段拼接请嵌套：<c>Concat(Concat(a, b), c)</c>；
            /// 两个操作数都<b>必须是 string</b>，数字 / 日期列要先转换：
            /// <c>Concat(Sql.Func.Cast(o.Qty).As&lt;string&gt;(), o.Status)</c>。
            /// </para>
            /// <para>
            /// ⚠️ <b>NULL 口径五家不齐（真库实测，V81）</b>，本库<b>不做</b>改写：
            /// SQL Server / Oracle / PostgreSQL 的 <c>CONCAT</c> <b>忽略</b> NULL
            /// （<c>CONCAT(NULL, 'x')</c> → <c>'x'</c>）；
            /// <b>MySQL 的 <c>CONCAT</c> 与 SQLite 的 <c>||</c> 遇 NULL 返回 NULL</b>。
            /// 而 C# 的 <c>null + "x"</c> 得 <c>"x"</c>。要在五库都拿到「NULL 当空串」，
            /// 显式包一层 <c>Coalesce</c>：<c>Concat(Coalesce(x.A, ""), x.B)</c>。
            /// </para>
            /// </summary>
            public static string Concat(string a, string b) { return Throw<string>(); }

            /// <summary>幂：<c>POWER(x, y)</c>（主计划 §4.14.8）。</summary>
            public static decimal Power(decimal value, decimal exponent) { return Throw<decimal>(); }

            /// <summary>取模：<c>MOD(a, b) / a % b</c>（主计划 §4.14.8）。
            /// <para>
            /// <b>★ 本方法是「数据库原生取模函数」的映射，语义随方言</b>：
            /// Oracle / PostgreSQL / MySQL 出 <c>MOD(a, b)</c>（Oracle 的实现是 <c>FLOOR</c> 语义，
            /// 符号随除数 ⇒ <c>MOD(-15, 4) = 1</c>）；SQL Server / SQLite 出 <c>(a % b)</c>。
            /// </para>
            /// <para>
            /// 若你要的是 <b>C# 的 <c>%</c> 语义</b>（<c>TRUNC</c>：符号随被除数 ⇒ <c>-15 % 4 = -3</c>），
            /// 请直接用 <c>%</c> 运算符 —— 五方言都受理，Oracle 上会自动展开为 <c>a - b*TRUNC(a / b)</c>。
            /// </para>
            /// </summary>
            public static decimal Mod(decimal value, decimal divisor) { return Throw<decimal>(); }

            // ── 日期时间函数（主计划 §4.14.6，方言差异最大的一块）──

            /// <summary>
            /// 当前<b>本地墙钟</b>：<c>SYSDATETIME() / NOW() / LOCALTIMESTAMP / SYSDATE</c> 等。
            /// <para>
            /// 五家都取<b>服务端所在时区</b>的墙上时间（不是 UTC、也不带时区标记），
            /// 且都带<b>亚秒精度（毫秒）</b>（D179 真库实测：连取 10 次不应全是 <c>.000</c>）。
            /// </para>
            /// <para>
            /// <b>各家的坑（都已在渲染期处理）</b>：
            /// Oracle 的 <c>SYSDATE</c> 是 <c>DATE</c>（<b>秒精度</b>）⇒ 用 <c>LOCALTIMESTAMP</c>；
            /// MySQL 的 <c>NOW()</c> 不带 fsp 也是秒精度 ⇒ 用 <c>NOW(3)</c>；
            /// SQLite 的 <c>datetime('now')</c> 只到秒 ⇒ 用 <c>strftime('%Y-%m-%d %H:%M:%f', …)</c>；
            /// PG 的 <c>NOW()</c> 是 <c>timestamptz</c>（读回变成 UTC 墙上时间）⇒ 用 <c>LOCALTIMESTAMP</c>。
            /// </para>
            /// </summary>
            public static DateTime Now() { return Throw<DateTime>(); }

            /// <summary>
            /// 当前 UTC 墙钟：<c>SYSUTCDATETIME() / UTC_TIMESTAMP(3) / now() AT TIME ZONE 'UTC'</c> 等。
            /// <para>与 <see cref="Now"/> 同样带毫秒；SQLite 用 <c>strftime('%Y-%m-%d %H:%M:%f','now')</c>。</para>
            /// </summary>
            public static DateTime UtcNow() { return Throw<DateTime>(); }

            /// <summary>
            /// 加时间增量：<c>DateAdd(dt, n, unit)</c>。参数顺序与 SQL 语序一致。
            /// <para>
            /// <b>★ 月末语义按日历（与 SQL Server 一致）</b>：2024-01-31 加 1 个月 = <b>2024-02-29</b>
            /// （夹到目标月最后一天，而不是溢出到 3 月）。这一条在 SQLite 上不是原生行为
            /// （它的 <c>'1 month'</c> 会给出 2024-03-02），由渲染期显式夹住（D176）。
            /// </para>
            /// <para>
            /// <b>周 = 7 天</b>（SQLite 没有 <c>week</c> modifier，渲染成「n × 7 天」）。
            /// </para>
            /// <para>
            /// ⚠️ <b>精度</b>：Oracle 的日期列若是 <c>DATE</c>，加减按天/小时/分/秒走的是
            /// <c>dt ± n</c>，结果仍是 <c>DATE</c>（<b>丢小数秒</b>）；<c>TIMESTAMP</c> 列请用月/年单位
            /// （走 <c>ADD_MONTHS</c>）或自己拼 <c>INTERVAL</c>。SQLite 的时间以 TEXT 存，
            /// <c>datetime()</c> 同样只到秒。
            /// </para>
            /// </summary>
            public static DateTime DateAdd(DateTime value, int amount, DateUnit unit) { return Throw<DateTime>(); }

            /// <summary>
            /// 时间差：<c>DateDiff(unit, start, end)</c>。单位在前，同 SQL 语序。
            /// <para>
            /// 语义统一为<b>「完整间隔」</b>：1.5 天 = <b>1</b>（不是 2），-1.5 天 = <b>-1</b>
            /// （<b>朝零</b>截断，同 C# 的 <c>(int)TimeSpan.TotalDays</c>）。
            /// 五家的实现路径不同（整数除法 / <c>TRUNC</c> / <c>TIMESTAMPDIFF</c> / <c>CAST</c> /
            /// 拆 INTERVAL 分量），但结果逐例对齐；SQL Server 上用「整日 × 86400 + 当日秒差」绕开
            /// <c>DATEDIFF(second)</c> 的 <b>68 年溢出</b>（D176）。
            /// </para>
            /// <para>
            /// ⚠️ <b>已知差异（SQL Server）</b>：它在算秒数时会先把两侧<b>截到整秒</b>，
            /// 因此两侧都带毫秒、且终点的毫秒小于起点时，结果可能比另四家<b>多 1 秒</b>。
            /// 需要逐毫秒精确时，先把两侧 <c>Sql.Func.Cast(x).As&lt;DateTime&gt;()</c>
            /// （或原生 <c>CAST(… AS datetime2(0))</c>）截断，或整条走 <c>Sql.Raw</c>。
            /// </para>
            /// </summary>
            public static int DateDiff(ElapsedUnit unit, DateTime start, DateTime end) { return Throw<int>(); }

            /// <summary>取时间部分：<c>DatePart(unit, dt)</c>（年/月/日等）。
            /// <para>
            /// <b>★ 年/月/日一般不用显式写</b>：<c>x.Col.Year</c> / <c>.Month</c> / <c>.Day</c>
            /// （<b>DateTime 列</b>）在翻译期会自动等价成 <c>DatePart</c>（V81f），
            /// 两条路产出<b>逐字节相同</b>的 SQL。⭐ <c>.Hour</c> / <c>.Minute</c> / <c>.Second</c>
            /// <b>不会</b>自动翻译 —— 见下面的单位支持表。
            /// </para>
            /// <para>
            /// <b>单位支持面（构建期就分高下）</b>：SQL Server 只映射了
            /// <c>Year / Month / Day</c>（出 <c>YEAR() / MONTH() / DAY()</c>），
            /// 其余单位在 SQL Server 上<b>构建期抛</b>；PostgreSQL / Oracle 出 <c>EXTRACT(unit FROM …)</c>、
            /// MySQL 出 <c>YEAR() / MONTH() / DAY() / HOUR() …</c>、SQLite 出
            /// <c>CAST(strftime('%Y', …) AS INTEGER)</c>。
            /// <b>Week 在 MySQL / SQLite 上不支持</b>（周定义跨库不一致）。
            /// 要「五库都成立」只用 <c>Year / Month / Day</c>。
            /// </para>
            /// <para>
            /// ⚠️ <b>SQLite 上必须 CAST 出整数</b>：<c>strftime</c> 返回 <b>TEXT</b>，而 SQLite 的
            /// 跨类型比较规则「整数恒小于文本」会让 <c>strftime('%Y', dt) = 2026</c> <b>恒为假</b>
            /// —— 查询静默返回 0 行、不报错。本库给 SQLite 的渲染套了
            /// <c>CAST(… AS INTEGER)</c>（V81f 真库实测修正：不带 CAST 是 0 行）。
            /// </para>
            /// </summary>
            public static int DatePart(DateUnit unit, DateTime value) { return Throw<int>(); }

            /// <summary>
            /// 截断到指定单位：<c>DateTrunc(unit, dt)</c>。
            /// <para>
            /// <b>单位支持面</b>：<c>Day</c> 五家都支持；<c>Year / Month / Week / Hour</c> 只有
            /// PostgreSQL / Oracle 支持（SQL Server 的 <c>DATETRUNC</c> 要 2022+，MySQL / SQLite
            /// 需字符串往返，三者都构建期抛）；<c>Second</c> 只有 PostgreSQL 支持。
            /// </para>
            /// <para>
            /// ⚠️ Oracle 的 <c>'DAY'</c> 是「本周第一天（周日）」不是「一天」，所以
            /// <c>Day</c> 单位在 Oracle 上渲染成<b>无格式串的</b> <c>TRUNC(x)</c>（D176 真库实测修正：
            /// 旧实现用 <c>TRUNC(x,'DAY')</c>，2024-01-31 会得到 <b>2024-01-28</b>，早 3 天且不报错）。
            /// </para>
            /// </summary>
            public static DateTime DateTrunc(DateUnit unit, DateTime value) { return Throw<DateTime>(); }

            /// <summary>
            /// 当月最后一天，固定为<b>当天零点</b>：<c>EOMONTH / LAST_DAY</c>。
            /// <para>
            /// Oracle 的 <c>LAST_DAY</c> 会保留输入的时分秒（<c>2024-01-31 13:45</c> → <c>13:45</c>），
            /// 另四家都是 00:00:00 —— 故 Oracle 上外套一层 <c>TRUNC</c> 与之对齐（D176 真库实测）。
            /// </para>
            /// </summary>
            public static DateTime EoMonth(DateTime value) { return Throw<DateTime>(); }

            /// <summary>
            /// 日期格式化（主计划 §4.14.2）：把 datetime 转成字符串。
            /// 格式串走 C# 标准 token 白名单（yyyy / MM / dd / HH / mm / ss / fff），
            /// 出现白名单之外的 token 构建期抛异常。
            /// </summary>
            public static string FormatDate(DateTime value, string format) { return Throw<string>(); }

            /// <summary>
            /// 类型转换（主计划 §4.14.2）：<c>Sql.Func.Cast(x).As&lt;int&gt;()</c> → <c>CAST(x AS INT)</c>。
            /// 返回中间态 <see cref="SqlCastExpr"/>，须调 <c>.As&lt;T&gt;()</c> 定型。
            /// <para>
            /// 目标类型关键词<b>按方言</b>解析：同一个 <c>As&lt;string&gt;(1000)</c> 在五家分别落为
            /// VARCHAR(1000) / VARCHAR(1000) / CHAR(1000) / VARCHAR2(1000) / TEXT。
            /// 矩阵见 MyOrmDocs/02-Proposals/MyOrm-V30-Cast-Target-Type-Matrix.md。
            /// </para>
            /// </summary>
            public static SqlCastExpr Cast(object value) { return CastThrow(); }

            private static SqlCastExpr CastThrow()
            {
                throw new InvalidOperationException(
                    "Sql.Func.Cast 只能在查询表达式里使用（如 .Select(x => Sql.Func.Cast(x.Qty).As<int>())）。"
                    + "它是表达式树标记，运行期被调用说明误用。");
            }

            private static T Throw<T>()
            {
                throw new InvalidOperationException(
                    "Sql.Func.* 只能在查询表达式里使用（如 .Where(x => Sql.Func.Length(x.Name) > 5)）。"
                    + "它是表达式树标记，不是可运行的方法——运行期被调用说明误用。");
            }
        }

        // ───────── CASE 双形态（V39 §2：拆成两个独立入口 + 两个独立 Builder）─────────
        // 旧入口 `Sql.Case.When(cond, v)` 与 `CaseBuilder` 已**退役**（硬切换、不留兼容层）：
        // 它的方法名 `Case` 要让位给简单式入口（一个 `Sql` 里放不下「方法 Case + 类 Case」）。
        // 迁移口径：`Sql.Case.When(c, v)` → `Sql.CaseWhen(c, v)`，其余链式调用一字不动。

        /// <summary>
        /// CASE <b>简单式</b>构造器（V39 §2 / D198）：<c>Sql.Case(操作数).When(值, 结果)….Else(…).End()</c>。
        /// <para>
        /// 渲染为 <c>CASE 操作数 WHEN 值 THEN 结果 … [ELSE 结果] END</c> —— 操作数落在
        /// <c>CASE</c> 与首个 <c>WHEN</c> 之间。只做<b>等值</b>匹配（SQL 标准行为）；
        /// 范围/多列判定请改用 <see cref="CaseWhen{T}(bool, T)"/> 搜索式。
        /// </para>
        /// <para>
        /// ★ 与搜索式<b>不可混用</b>：两形态各有一个独立 Builder 类型，把条件写进简单式
        /// （或裸值写进搜索式）会直接<b>编译失败</b>（<c>CS1503</c>）—— 不靠运行期判定。
        /// 详见 MyOrmDocs/02-Proposals/MyOrm-V39-Case-Dual-Form-And-Func-Like.md §2.3。
        /// </para>
        /// <para>
        /// ★ <b>结果类型由第一个 <c>When</c> 的结果推断</b>（D198）：<c>.End()</c> 不再需要写
        /// <c>&lt;TResult&gt;</c>，且后续 <c>When</c> / <c>Else</c> 的结果必须与它同类型 ——
        /// 「THEN 写 int、ELSE 写 string、End&lt;int&gt;」这种<b>类型说谎</b>从运行期提前到编译期。
        /// </para>
        /// </summary>
        /// <typeparam name="T">操作数类型（由实参推断）。</typeparam>
        /// <param name="operand">被匹配的表达式，如 <c>o.Status</c>。</param>
        public static SimpleCaseBuilder<T> Case<T>(T operand)
        {
            throw CaseMisuse();
        }

        /// <summary>
        /// CASE <b>搜索式</b>构造器（V39 §2 / D198）：<c>Sql.CaseWhen(条件, 结果).When(条件, 结果)….Else(…).End()</c>。
        /// <para>
        /// 渲染为 <c>CASE WHEN 条件 THEN 结果 … [ELSE 结果] END</c> —— 这也是旧
        /// <c>Sql.Case.When(…)</c> 的迁移目标（只换方法名，链上其余调用不变）。
        /// </para>
        /// <para>
        /// 结果类型 <typeparamref name="T"/> 由<b>首个 THEN 值</b>推断，后续 <c>When</c> / <c>Else</c>
        /// 必须同类型，<c>.End()</c> 直接返回该类型（D198）。确实要混类型时显式写
        /// <c>Sql.CaseWhen&lt;object&gt;(…)</c>，但跨库读回会更脆 —— 不推荐。
        /// </para>
        /// <para>
        /// WHEN 的<b>条件位不允许出现子查询</b>（Oracle 官方红线，V39 §3）；THEN/ELSE 的
        /// <b>值位可以嵌标量子查询</b>（<c>(SELECT …)</c>），五方言均支持。
        /// </para>
        /// </summary>
        /// <typeparam name="T">THEN / ELSE 的结果类型。</typeparam>
        /// <param name="condition">第一个 WHEN 的条件。</param>
        /// <param name="result">条件命中时的结果。</param>
        public static SearchedCaseBuilder<T> CaseWhen<T>(bool condition, T result)
        {
            throw CaseMisuse();
        }

        /// <summary>
        /// 搜索式的首个 THEN 是<b>标量子查询</b>时的重载：结果类型取投影类型
        /// （<c>CaseWhen(c, db.From&lt;X&gt;()…Select(x =&gt; x.Amount))</c> ⇒ <c>T = Amount 的类型</c>）。
        /// </summary>
        /// <typeparam name="T">子查询投影的 CLR 类型。</typeparam>
        /// <param name="condition">第一个 WHEN 的条件。</param>
        /// <param name="result">标量子查询（未执行，按表达式翻译成 <c>(SELECT …)</c>）。</param>
        public static SearchedCaseBuilder<T> CaseWhen<T>(bool condition, IProjection<T> result)
        {
            throw CaseMisuse();
        }

        private static Exception CaseMisuse()
        {
            return new InvalidOperationException(
                "Sql.Case / Sql.CaseWhen 只能在查询表达式里使用"
                + "（如 .Select(x => Sql.CaseWhen(x.Status == \"Paid\", 1).Else(0).End())）。"
                + "它们是表达式树标记，运行期被调用说明误用。");
        }

        /// <summary>
        /// CASE <b>简单式</b>链构造器（<c>Sql.Case(操作数)</c> 的返回类型）。也是表达式树标记。
        /// <para>
        /// 单独一个类型、而不是给同一 Builder 挂两个 <c>When</c> 重载 —— 后者会让
        /// <c>When(bool, T)</c> 与 <c>When(TOperand, T)</c> 并存，<c>bool</c> 实参
        /// 优先命中前者而<b>静默编过</b>，产出语义错误的 SQL（V39 §2.3）。
        /// </para>
        /// <para>
        /// 两阶段定型（D198）：第一阶段的 <c>When</c> 只带<b>操作数</b>类型，
        /// 结果类型由它的第二个实参推断，返回第二阶段 Builder。
        /// </para>
        /// </summary>
        /// <typeparam name="TOperand">操作数类型（= WHEN 值的类型）。</typeparam>
        public sealed class SimpleCaseBuilder<TOperand>
        {
            /// <summary>追加一个「值 → 结果」分支；<b>结果类型在这里被推断并锁定</b>。</summary>
            public SimpleCaseBuilder<TOperand, TResult> When<TResult>(TOperand value, TResult result)
            {
                throw CaseBuildMisuse();
            }

            /// <summary>同样的一支，但结果是标量子查询（<c>TResult</c> 取投影类型）。</summary>
            public SimpleCaseBuilder<TOperand, TResult> When<TResult>(TOperand value, IProjection<TResult> result)
            {
                throw CaseBuildMisuse();
            }
        }

        /// <summary>
        /// CASE <b>简单式</b>第二阶段链（结果类型已锁定）。也是表达式树标记。
        /// </summary>
        /// <typeparam name="TOperand">操作数类型（= WHEN 值的类型）。</typeparam>
        /// <typeparam name="TResult">结果类型（由首个 When 推断，之后不可变）。</typeparam>
        public sealed class SimpleCaseBuilder<TOperand, TResult>
        {
            /// <summary>追加一个「值 → 结果」分支（结果必须已是 <typeparamref name="TResult"/>）。</summary>
            public SimpleCaseBuilder<TOperand, TResult> When(TOperand value, TResult result)
            {
                throw CaseBuildMisuse();
            }

            /// <summary>追加一个「值 → 标量子查询」分支。</summary>
            public SimpleCaseBuilder<TOperand, TResult> When(TOperand value, IProjection<TResult> result)
            {
                throw CaseBuildMisuse();
            }

            /// <summary>追加 ELSE 结果。不写则 SQL 语义为 ELSE NULL。</summary>
            public SimpleCaseBuilder<TOperand, TResult> Else(TResult value)
            {
                throw CaseBuildMisuse();
            }

            /// <summary>追加 ELSE 的标量子查询。</summary>
            public SimpleCaseBuilder<TOperand, TResult> Else(IProjection<TResult> value)
            {
                throw CaseBuildMisuse();
            }

            /// <summary>终端（对应 SQL 原文 <c>END</c>），直接返回结果类型。</summary>
            public TResult End()
            {
                throw CaseBuildMisuse();
            }
        }

        /// <summary>
        /// CASE <b>搜索式</b>链构造器（<c>Sql.CaseWhen(条件, 结果)</c> 的返回类型）。也是表达式树标记。
        /// </summary>
        /// <typeparam name="T">THEN / ELSE 的结果类型。</typeparam>
        public sealed class SearchedCaseBuilder<T>
        {
            /// <summary>追加一个「条件 → 结果」分支（结果必须已是 <typeparamref name="T"/>）。</summary>
            public SearchedCaseBuilder<T> When(bool condition, T result)
            {
                throw CaseBuildMisuse();
            }

            /// <summary>追加一个「条件 → 标量子查询」分支。</summary>
            public SearchedCaseBuilder<T> When(bool condition, IProjection<T> result)
            {
                throw CaseBuildMisuse();
            }

            /// <summary>追加 ELSE 结果。</summary>
            public SearchedCaseBuilder<T> Else(T value)
            {
                throw CaseBuildMisuse();
            }

            /// <summary>追加 ELSE 的标量子查询。</summary>
            public SearchedCaseBuilder<T> Else(IProjection<T> value)
            {
                throw CaseBuildMisuse();
            }

            /// <summary>终端（对应 SQL 原文 <c>END</c>），直接返回结果类型。</summary>
            public T End()
            {
                throw CaseBuildMisuse();
            }
        }

        private static Exception CaseBuildMisuse()
        {
            return new InvalidOperationException(
                "Sql.Case / Sql.CaseWhen 只能在查询表达式里使用。它是表达式树标记，运行期被调用说明误用。");
        }

        // ───────── INSERT 值位的 DEFAULT（D197）─────────

        /// <summary>
        /// INSERT 值行的 <c>DEFAULT</c> 关键字：<c>INSERT … VALUES (DEFAULT, …)</c>（D197）。
        /// <para>
        /// <b>只能作 <see cref="InsertBuilder{T}.ValuesRaw"/> 值行的顶层值</b>，例如
        /// <c>new { CreatedAt = Sql.Default&lt;DateTime&gt;(), Qty = 1 }</c>。
        /// 它是<b>语句级关键字</b>，不是值表达式：嵌在 <c>COALESCE</c> / 算术里会渲染出非法 SQL，
        /// 翻译器在构建期否决（Feature = <c>"DEFAULT"</c>）。
        /// </para>
        /// <para>
        /// 想「让数据库生成」还有更省事的一条：<b>把该属性从 <c>ValuesRaw</c> 的对象里省掉</b>
        /// —— 列不进 INSERT 列清单，DEFAULT 自然生效，且在五家都合法（SQLite 的 VALUES 列表
        /// 不认 <c>DEFAULT</c> 关键字，本库按能力位 <c>SupportsSetDefault</c> 构建期否决）。
        /// </para>
        /// </summary>
        /// <typeparam name="T">该列的 CLR 类型（只为让表达式树有类型，运行期不使用）。</typeparam>
        public static T Default<T>()
        {
            throw new InvalidOperationException(
                "Sql.Default<T>() 只能作为 Insert().ValuesRaw(...) 值行的顶层值（如 new { CreatedAt = Sql.Default<DateTime>() }）。"
                + "它是表达式树标记，运行期被调用说明误用。");
        }

        // ───────── 分组元素（D222：ROLLUP / CUBE / GROUPING SETS）─────────
        // ★★ 这三个标记只在「部分数据库」上成立，且本库**不做 UNION ALL 模拟**。
        //    哪一家没有该语法，就在那一家**构建期否决**（报文给三条出路）。
        //    三个标记只能出现在 GroupBy(...) 的 object[] 里，写错位置（如 Select 里）会被拦。
        //
        // 为什么用标记而不是链式方法（RollupBy / WithRollup）：
        //   GroupBy 在 IFrom 族上已有 **36 个签名**（1~8 张表 × 1~n 个分组键：1+2+…+8）。
        //   新增 RollupBy 就得在这 36 个之外再复制一份 = +36 个方法，与 D194「收缩 API 面」
        //   方向相反；而标记写在数组里，**所有 arity 自动获得该能力**，零新增签名。
        //   （2026-11-10 复核订正：原文写「IFrom(20) 与 IGroupResult(20) = +40」是错的 ——
        //     IGroupResult 上**没有任何 GroupBy**，GroupBy 只声明在 IFrom 族，且是 36 个不是 20 个。）

        /// <summary>
        /// 分组元素 <c>ROLLUP(c1, c2, …)</c>：<b>逐级小计</b>（含总计）。
        /// <para>
        /// <b>★ 只有部分数据库支持</b>（实机实测）：SQL Server ✓、PostgreSQL ✓、Oracle ✓、
        /// <b>MySQL ✓（但渲染成后缀 <c>GROUP BY c1, c2 WITH ROLLUP</c>）</b>、
        /// <b>SQLite ✗ 构建期否决</b>（<c>no such function: ROLLUP</c>）。
        /// </para>
        /// <para>
        /// <b>本库不做 <c>UNION ALL</c> 模拟</b>：模拟要改动整条语句的骨架（<c>GROUP BY</c> → 多条查询并集），
        /// 会与 <c>HAVING</c> / <c>ORDER BY</c> / 分页 / 嵌套派生表交叉，还要为 <c>GROUPING()</c>
        /// 在每一支替换成字面量 —— 属「不可控的复杂度」，不如在构建期直接说清。
        /// </para>
        /// <para>
        /// <b>用法</b>：只能写在 <c>GroupBy</c> 的编译期数组里，且必须是数组的<b>最后一个元素</b>
        /// （MySQL 的 <c>WITH ROLLUP</c> 是后缀，只能出现一次）。分组元素之间的先后不影响分组集，
        /// 所以「放最后」不损失语义。
        /// </para>
        /// <para>
        /// <b>配套</b>：小计行里被折叠的列是 <c>NULL</c>，与「数据本身是 NULL」不可区分 ——
        /// 必须用 <see cref="Func"/> 上的 <c>Grouping</c> 标记才能分辨。
        /// </para>
        /// </summary>
        /// <param name="columns">参与分组的列（至少一列）。</param>
        public static object Rollup(params object[] columns) { return GroupingElementThrow("Rollup"); }

        /// <summary>
        /// 分组元素 <c>CUBE(c1, c2, …)</c>：<b>所有维度组合</b>（含总计）。
        /// <para>
        /// <b>★ 覆盖面比 <see cref="Rollup"/> 更窄</b>（实机实测）：SQL Server ✓、PostgreSQL ✓、Oracle ✓、
        /// <b>MySQL ✗ 构建期否决</b>（<c>'CUBE' is not supported</c>）、<b>SQLite ✗ 构建期否决</b>。
        /// </para>
        /// <para>
        /// 即使将来做模拟也不划算：<c>CUBE</c> 的分组集是 <b>2^n</b> 个（4 列 = 16 支、5 列 = 32 支），
        /// 参数与 SQL 文本都会成倍膨胀，并轻易撞上语句参数上限。
        /// </para>
        /// </summary>
        /// <param name="columns">参与分组的列（至少一列）。</param>
        public static object Cube(params object[] columns) { return GroupingElementThrow("Cube"); }

        /// <summary>
        /// 一个分组集 <c>(c1, c2, …)</c>，与其它分组集并列写进 <c>GroupBy</c> 数组即生成
        /// <c>GROUP BY GROUPING SETS (…)</c>。<b>无参形式 <c>GroupingSet()</c> 表示空集 <c>()</c>（总计行）</b>。
        /// <para>
        /// <b>★ 只有部分数据库支持</b>（实机实测）：SQL Server ✓、PostgreSQL ✓、Oracle ✓、
        /// <b>MySQL ✗ 构建期否决</b>（<c>' GROUPING_SETS' is not supported</c>）、<b>SQLite ✗ 构建期否决</b>。
        /// </para>
        /// <para>
        /// 分组集个数由你给定，可大可小 —— 也正因为<b>分支数不受库控制</b>，
        /// 这条路不适合用 <c>UNION ALL</c> 兜底（没有稳定的成本上界）。
        /// </para>
        /// </summary>
        /// <param name="columns">本分组集包含的列；<b>不传 = 空集</b>（只有总计行）。</param>
        public static object GroupingSet(params object[] columns) { return GroupingElementThrow("GroupingSet"); }

        private static object GroupingElementThrow(string name)
        {
            throw new InvalidOperationException(
                "Sql." + name + "(…) 只能写在 GroupBy(...) 的编译期数组里，"
                + "例如 .GroupBy(x => new object[] { x.Region, Sql.Rollup(x.Year, x.Month) })。"
                + "它是表达式树标记，不是可运行的方法 —— 运行期被调用说明误用。");
        }

        // ───────── 表达式内聚合（V19 §3.1，GROUP BY / HAVING 用）─────────
        // 与 ITerminal 上的终态聚合（Sum/Average/Count/…，执行并返回标量）不同：
        // 这批是「表达式树标记」，只出现在 SELECT / HAVING / ORDER BY 的 lambda 里，
        // 由翻译器识别成 AggregateNode；运行期被真正调用即抛。

        /// <summary><c>COUNT(*)</c>。无参数形态，返回固定 long。</summary>
        public static long Count() { return AggThrow<long>(); }

        /// <summary><c>COUNT(expr)</c>。NULL 不计数，返回固定 long。</summary>
        public static long Count<T>(T value) { return AggThrow<long>(); }

        /// <summary><c>COUNT(DISTINCT expr)</c>。NULL 不计数，返回固定 long。</summary>
        public static long CountDistinct<T>(T value) { return AggThrow<long>(); }

        /// <summary><c>SUM(expr)</c>。返回跟随参数类型，需要提升写 <c>Sql.Sum&lt;long&gt;(intCol)</c>。</summary>
        public static T Sum<T>(T value) { return AggThrow<T>(); }

        /// <summary><c>SUM(DISTINCT expr)</c>。返回跟随参数类型。</summary>
        public static T SumDistinct<T>(T value) { return AggThrow<T>(); }

        /// <summary>
        /// <c>AVG(expr)</c>。固定返回 decimal。
        /// <para>
        /// <b>★ 整型实参会自动提升（D208）</b>：SQL Server 的 <c>AVG(int)</c> 返回 <b>int</b>
        /// （<c>AVG(1,2)</c> = 1），其余四家返回小数。所以整型实参在该方言上会补一个
        /// <c>* 1.0</c>（<c>AVG(x * 1.0)</c>），decimal 实参不动 —— 与终态
        /// <c>.Average(...)</c> 用的是同一个能力位 <c>AverageOverIntegralTruncates</c>。
        /// 这是「C# 返回 decimal、SQL 却给了整数」的那类静默偏差，金样测试看不见，只有真库对值能发现。
        /// </para>
        /// </summary>
        public static decimal Avg<T>(T value) { return AggThrow<decimal>(); }

        /// <summary><c>AVG(DISTINCT expr)</c>。固定返回 decimal。</summary>
        public static decimal AvgDistinct<T>(T value) { return AggThrow<decimal>(); }

        /// <summary><c>MIN(expr)</c>。返回跟随参数类型。</summary>
        public static T Min<T>(T value) { return AggThrow<T>(); }

        /// <summary><c>MAX(expr)</c>。返回跟随参数类型。</summary>
        public static T Max<T>(T value) { return AggThrow<T>(); }

        // ───────── 条件聚合（D204）：对应 SQL 标准的 agg(x) FILTER (WHERE c) ─────────
        //
        // 为什么单独一组方法名、而不是给 Sum/Count 加重载：
        // `Count(bool)` 会与 `Count<T>(T)` 二义（`Count(x.S == "A")` 两个都匹配），
        // 编译器选哪个取决于推断细节 —— 这类"能编过但选错重载"正是本库要避免的。
        //
        // 渲染形态：五方言统一改写成 `AGG(CASE WHEN c THEN x END)`（真库实测与原生
        // FILTER 逐项等价）。所以用户不需要知道"哪个库支持 FILTER"。

        /// <summary>
        /// <c>COUNT(*) FILTER (WHERE 条件)</c>：只数满足条件的行。
        /// <para>
        /// 渲染成 <c>COUNT(CASE WHEN 条件 THEN 1 END)</c>。与 <c>Where</c> 的区别：
        /// <c>Where</c> 会把整行滤掉（同一 SELECT 里所有聚合都受影响），
        /// 而本方法<b>只影响它自己这一列</b> —— 这是「一行里同时算合格数 / 不良数」的唯一写法。
        /// </para>
        /// <para>
        /// 返回 <c>long</c>；一行都不满足时是 <b>0</b>（不是 NULL，计数类聚合对空集返回 0）。
        /// </para>
        /// </summary>
        /// <param name="condition">参与计数的条件。</param>
        public static long CountIf(bool condition) { return AggThrow<long>(); }

        /// <summary>
        /// <c>SUM(expr) FILTER (WHERE 条件)</c>：只累加满足条件的行。
        /// <para>
        /// 渲染成 <c>SUM(CASE WHEN 条件 THEN expr END)</c>。<b>一行都不满足时返回 NULL</b>
        /// （不是 0）—— 与 SQL 的 SUM 对空集的语义一致；要 0 兜底请包
        /// <c>Sql.Func.Coalesce(Sql.SumIf(x.Qty, c), 0m)</c>。
        /// </para>
        /// <para>
        /// ⚠️ <b>不要</b>用 <c>Sum(CaseWhen(c, x).Else(0).End())</c> 代替：
        /// 那在 SUM 上恰好等价（加 0 不改变和），但同样的写法套到 <c>Avg</c> / <c>Count</c> 上
        /// 就会静默错值（把不满足的行算成 0 参与平均 / 被数进去）。
        /// </para>
        /// </summary>
        /// <typeparam name="T">被聚合值的类型。</typeparam>
        /// <param name="value">被累加的表达式。</param>
        /// <param name="condition">参与累加的条件。</param>
        public static T SumIf<T>(T value, bool condition) { return AggThrow<T>(); }

        /// <summary>
        /// <c>AVG(expr) FILTER (WHERE 条件)</c>：只对满足条件的行求平均。
        /// <para>
        /// 渲染成 <c>AVG(CASE WHEN 条件 THEN expr END)</c>。不满足的行贡献 NULL 并被忽略，
        /// 所以<b>分母只算满足条件的行</b>；一行都不满足时返回 NULL。
        /// </para>
        /// </summary>
        /// <typeparam name="T">被聚合值的类型。</typeparam>
        /// <param name="value">被求平均的表达式。</param>
        /// <param name="condition">参与平均的条件。</param>
        public static decimal AvgIf<T>(T value, bool condition) { return AggThrow<decimal>(); }

        /// <summary><c>MIN(expr) FILTER (WHERE 条件)</c>：只在满足条件的行里取最小值。</summary>
        /// <typeparam name="T">被聚合值的类型。</typeparam>
        /// <param name="value">取值表达式。</param>
        /// <param name="condition">参与取值的条件。</param>
        public static T MinIf<T>(T value, bool condition) { return AggThrow<T>(); }

        /// <summary><c>MAX(expr) FILTER (WHERE 条件)</c>：只在满足条件的行里取最大值。</summary>
        /// <typeparam name="T">被聚合值的类型。</typeparam>
        /// <param name="value">取值表达式。</param>
        /// <param name="condition">参与取值的条件。</param>
        public static T MaxIf<T>(T value, bool condition) { return AggThrow<T>(); }

        private static T AggThrow<T>()
        {
            throw new InvalidOperationException(
                "Sql.Count/Sum/Avg/Min/Max 只能在查询表达式里使用（如 .Select(x => new { Total = Sql.Sum(x.Qty) })"
                + " 或 .Having((b, d) => Sql.Count() > 1)）。"
                + "它们是表达式树标记，不是可运行的方法——运行期被调用说明误用。");
        }

        // ───────── 字符串聚合（V63：STRING_AGG / GROUP_CONCAT / LISTAGG）─────────

        /// <summary>
        /// 字符串聚合：把分组内的值拼成一个字符串，如 <c>STRING_AGG(expr, separator)</c>。
        /// <para>
        /// <b>逐方言形态</b>（无排序形态）：SQL Server / PostgreSQL <c>STRING_AGG(x, s)</c>、
        /// MySQL / SQLite <c>GROUP_CONCAT(x, s)</c>、Oracle <c>LISTAGG(x, s)</c>。
        /// 排序位见下面那个重载。
        /// </para>
        /// <para>
        /// <b>⚠️ 空集 / 全 NULL 的组返回 NULL，不是空串</b>（2026-11-10 五引擎实测，五家一致）：
        /// 组内没有可拼接的值时，<c>STRING_AGG</c> / <c>GROUP_CONCAT</c> / <c>LISTAGG</c>
        /// 在五家都返回 <c>NULL</c>。这与 C# 的 <c>string.Join(",", 空集合)</c> 得 <c>""</c>
        /// <b>不同</b> —— 想拿到空串请在投影里 <c>COALESCE</c> 兜底，
        /// 或把目标成员声明成可空并接受 <c>null</c>。
        /// </para>
        /// <para>
        /// <b>⚠️ 分隔符必须显式给、且必须是编译期字符串常量</b>：
        /// ① <b>不能为 null</b> —— Oracle 的 <c>LISTAGG</c> 省略分隔符时默认用 <c>NULL</c>（不是逗号），
        /// 而 MySQL 的 <c>GROUP_CONCAT</c> 默认是逗号，允许 null 会让同一份链在不同方言上<b>静默不同</b>；
        /// ② <b>必须是编译期常量</b> —— MySQL 的 <c>SEPARATOR</c> 语法只接受字符串字面量，
        /// 本库统一把分隔符内联为 SQL 字面量（转义后无注入面）以保证跨方言一致。
        /// </para>
        /// <para>
        /// <b>好例</b>：
        /// <code>
        /// // 按工单把条码拼成一串（默认逗号分隔）
        /// .GroupBy(x => new object[] { x.LotNo })
        /// .Select(x => new { x.LotNo, Barcodes = Sql.StringAgg(x.Barcode, ",") })
        /// // 参数位可放任意可翻译表达式（含跨表拼接）—— 但拼接必须用 Concat，不能用 +（见 Sql.Func.Concat）
        /// .Select((a, b) => new { a.LotNo, Names = Sql.StringAgg(Sql.Func.Concat(a.Name, b.Country), ", ") })
        /// </code>
        /// </para>
        /// <para>
        /// <b>坏例</b>：
        /// <code>
        /// // ✗ 分隔符是运行期变量（不是编译期常量）—— 构建期抛
        /// string sep = GetSeparator();
        /// .Select(x => new { V = Sql.StringAgg(x.Barcode, sep) })
        /// // ✗ 分隔符为 null —— 构建期抛（Oracle 会变成「无分隔符」，与 MySQL 的逗号静默不同）
        /// .Select(x => new { V = Sql.StringAgg(x.Barcode, null) })
        /// // ✗ 拼多列用 +：C# 的字符串 + 在表达式树里是 Add 节点，会被当数值加法渲染（见 V62 头号陷阱）
        /// .Select((a, b) => new { V = Sql.StringAgg(a.Name + b.Country, ",") })
        /// </code>
        /// </para>
        /// </summary>
        /// <typeparam name="T">被聚合的值类型（跟随参数类型，与 <c>Sql.Sum</c> 同款）。</typeparam>
        /// <param name="value">被聚合的表达式。</param>
        /// <param name="separator">分隔符（编译期字符串常量，不可为 null）。</param>
        /// <returns>拼接后的字符串。</returns>
        public static string StringAgg<T>(T value, string separator) { return StringAggThrow(); }

        /// <summary>
        /// 带<b>聚合内排序</b>的字符串聚合：<c>STRING_AGG(expr, separator) WITHIN GROUP (ORDER BY …)</c>。
        /// <para>
        /// <b>逐方言形态</b>：SQL Server / Oracle 走 <c>WITHIN GROUP (ORDER BY …)</c>；
        /// PostgreSQL 把 <c>ORDER BY</c> 写在<b>参数列表内、所有参数之后</b>（<c>string_agg(x, s ORDER BY k)</c>）；
        /// MySQL 写在 <c>SEPARATOR</c> <b>之前</b>（<c>GROUP_CONCAT(x ORDER BY k SEPARATOR s)</c>）；
        /// <b>SQLite 不支持</b> —— 它的 <c>GROUP_CONCAT</c> 要 3.44.0+ 才接受函数内 <c>ORDER BY</c>
        /// （本项目基线取 3.39），故带排序时<b>构建期抛</b>，除非显式打开
        /// <c>WaahDBLOptions.AllowStringAggOrderByDowngrade</c>（那样会丢弃排序段，结果顺序由库自定）。
        /// </para>
        /// <para>
        /// <b>排序位形态</b>与查询级 <c>OrderBy</c> 同款：<b>编译期数组字面量</b>，
        /// 元素是列，或带 <c>.Asc()</c> / <c>.Desc(…)</c> 标记的列。
        /// </para>
        /// <para>
        /// <b>好例</b>：
        /// <code>
        /// // 按 Seq 升序把条码串起来（顺序确定，跨方言一致）
        /// .GroupBy(x => new object[] { x.LotNo })
        /// .Select(x => new { x.LotNo, Barcodes = Sql.StringAgg(x.Barcode, ",", new object[] { x.Seq }) })
        /// // 降序 + NULL 排位
        /// .Select(x => new { V = Sql.StringAgg(x.Barcode, "|", new object[] { x.Seq.Desc(NullPosition.Last) }) })
        /// </code>
        /// </para>
        /// <para>
        /// <b>坏例</b>：
        /// <code>
        /// // ✗ 排序键不是编译期数组字面量 —— 构建期抛
        /// .Select(x => new { V = Sql.StringAgg(x.Barcode, ",", x.Seq) })
        /// // ✗ SQLite 上带排序 —— 构建期抛（或打开选项接受「无顺序保证」）
        /// .Select(x => new { V = Sql.StringAgg(x.Barcode, ",", new object[] { x.Seq }) })
        /// </code>
        /// </para>
        /// </summary>
        /// <typeparam name="T">被聚合的值类型。</typeparam>
        /// <param name="value">被聚合的表达式。</param>
        /// <param name="separator">分隔符（编译期字符串常量，不可为 null）。</param>
        /// <param name="sortKeys">排序键（<c>new object[]{ … }</c> 编译期数组字面量）。</param>
        /// <returns>拼接后的字符串。</returns>
        public static string StringAgg<T>(T value, string separator, object sortKeys) { return StringAggThrow(); }

        private static string StringAggThrow()
        {
            throw new InvalidOperationException(
                "Sql.StringAgg 只能在查询表达式里使用（如 .Select(x => new { Names = Sql.StringAgg(x.Name, \",\") })"
                + " 或 .Select(x => new { Names = Sql.StringAgg(x.Name, \",\", new object[] { x.Seq }) })）。"
                + "它是表达式树标记，不是可运行的方法——运行期被调用说明误用。");
        }

        /// <summary>显式大于比较：<c>a &gt; b</c>（任意可比较类型，主计划 §4.16.2 形态 C）。</summary>
        public static bool Gt<T>(T left, T right) { return CompareThrow(); }

        /// <summary>显式大于等于：<c>a &gt;= b</c>。</summary>
        public static bool Gte<T>(T left, T right) { return CompareThrow(); }

        /// <summary>显式小于：<c>a &lt; b</c>。</summary>
        public static bool Lt<T>(T left, T right) { return CompareThrow(); }

        /// <summary>显式小于等于：<c>a &lt;= b</c>。</summary>
        public static bool Lte<T>(T left, T right) { return CompareThrow(); }

        /// <summary>
        /// <c>Sql.Raw</c> 参数载体的工厂（<b>真工厂</b>，不是表达式树标记）。
        /// <para>
        /// 用法：<c>Sql.Raw&lt;bool&gt;("o.qty &gt; @qty", Sql.Param("qty", 5m))</c> —— 片段里的 <c>@qty</c>
        /// 由这里登记的名字驱动，<b>不靠扫片段去猜名字</b>，因此参数名风格完全由程序员决定
        /// （<c>qty</c> / <c>Qty</c> / <c>p_qty</c> 都行；大小写敏感，须与片段里逐字一致）。
        /// </para>
        /// <para>
        /// <b>同一个名字可以在片段里重复出现</b>（一个值用在多处）：载体登记 1 条、片段引用 N 次即可。
        /// 反过来，<b>同一次调用里登记两条同名载体</b>是构建期错误（值会互相覆盖）。
        /// </para>
        /// <para>
        /// <b>命名空间</b>：载体名不得形如 <c>p0</c> / <c>p12</c> —— 那是渲染期给常规参数自动编号的
        /// 空间（见各家 <c>RenderParameter</c>），撞上就是「同名不同值」。
        /// </para>
        /// <para>
        /// 本重载按值类型走白名单推导（<c>decimal</c> 另补 (18,6) 兜底）。
        /// 推不出 <c>DbType</c> 的值（<c>DateTimeOffset</c> / <c>TimeSpan</c> / <c>char</c> / <c>uint</c> / <c>null</c> …）
        /// 请用带显式声明的那个重载。
        /// </para>
        /// <para>
        /// ★ <b>D183：不确定写哪个时，优先用 <see cref="Param{T}(string, T)"/></b> —— 它把
        /// 「你写的类型」原样记进声明（含可空标注），<b>空值</b>时这一点是决定性的：
        /// <c>Param("span", null)</c> 什么类型都没说，<c>Param&lt;TimeSpan?&gt;("span", null)</c>
        /// 才能让 PG 绑 <c>interval</c>、Oracle 绑 <c>INTERVAL DAY TO SECOND</c>。
        /// </para>
        /// </summary>
        /// <param name="name">逻辑参数名（<b>不含</b>前缀；写 <c>@qty</c> / <c>:qty</c> 会被剥成 <c>qty</c>）。</param>
        /// <param name="value">参数值。</param>
        public static ParamNode Param(string name, object value)
        {
            return new ParamNode(name, value);
        }

        /// <summary>
        /// <c>Sql.Raw</c> 参数载体的工厂（<b>带显式 CLR 类型声明</b>，D183）。
        /// <para>
        /// <b>为什么需要它</b>：<see cref="Param(string, object)"/> 只能按<b>运行时值</b>推断类型，
        /// 于是两类场景无法表达：
        /// </para>
        /// <list type="number">
        /// <item><b>可空类型</b>：<c>Param("span", null)</c> 的 <c>null</c> 不带任何类型信息，
        /// 执行层没法知道它是「可空时长」还是「可空整数」，而这两者在 PG / Oracle 上的载体完全不同
        /// （<c>interval</c> vs <c>bigint</c>）。写成 <c>Param&lt;TimeSpan?&gt;("span", null)</c> 就明确了。</item>
        /// <item><b>值类型会「撞车」的类型</b>：<c>TimeSpan</c> 与 <c>long</c> 的中立声明都是
        /// <c>DbType.Int64</c>，只有声明 CLR 类型才能区分。</item>
        /// </list>
        /// <para>
        /// <b>泛型实参保留可空标注</b>（<c>TimeSpan?</c> 原样记录，不剥皮）——
        /// 是否可空是声明者写的意图，剥掉就丢了信息。
        /// </para>
        /// </summary>
        /// <typeparam name="T">参数的声明类型（可空形式如 <c>TimeSpan?</c> 请显式写出）。</typeparam>
        /// <param name="name">逻辑参数名（<b>不含</b>前缀）。</param>
        /// <param name="value">参数值。</param>
        public static ParamNode Param<T>(string name, T value)
        {
            return new ParamNode(name, value, null, null, null, null, typeof(T));
        }

        /// <summary>
        /// <c>Sql.Raw</c> 参数载体的工厂（<b>显式 CLR 类型 + 显式 DbType / 长度 / 精度</b>，D183）。
        /// </summary>
        /// <typeparam name="T">参数的声明类型。</typeparam>
        /// <param name="name">逻辑参数名（不含前缀）。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数声明类型；<c>null</c> = 交由白名单推导。</param>
        /// <param name="size">字符串长度；<c>null</c> = 不限。</param>
        /// <param name="precision">decimal 精度；<c>null</c> = 缺省 18。</param>
        /// <param name="scale">decimal 小数位；<c>null</c> = 缺省 6。</param>
        public static ParamNode Param<T>(
            string name, T value, DbType? dbType, int? size, byte? precision, byte? scale)
        {
            return new ParamNode(name, value, dbType, size, precision, scale, typeof(T));
        }

        /// <summary>
        /// <c>Sql.Raw</c> 参数载体的工厂（<b>带显式类型声明</b>，补白名单盲区）。
        /// </summary>
        /// <param name="name">逻辑参数名（不含前缀）。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数声明类型；<c>null</c> = 交由白名单推导 / ADO.NET 自行判断。</param>
        /// <param name="size">字符串长度；<c>null</c> = 不限。</param>
        /// <param name="precision">decimal 精度；<c>null</c> = 缺省 18。</param>
        /// <param name="scale">decimal 小数位；<c>null</c> = 缺省 6（不给会被部分 ADO.NET 版本按 0 截断）。</param>
        public static ParamNode Param(string name, object value, DbType? dbType, int? size, byte? precision, byte? scale)
        {
            return new ParamNode(name, value, dbType, size, precision, scale);
        }

        /// <summary>
        /// 原生 SQL 片段（<b>表达式级逃生舱</b>，单泛型入口）。
        /// <para>
        /// <b>定位</b>：当某段 SQL 无法用受支持的能力表达（方言专有函数、<see cref="Func"/> 未收录的函数、
        /// 非标语法）时，由用户显式手写这一段并嵌进表达式树。它不是常规路径，是「最后一道门」。
        /// </para>
        /// <para>
        /// <b>⚠️ 类型责任在调用方</b>：泛型实参 <c>T</c> 必须与片段在数据库里<b>实际返回的类型</b>一致。
        /// 本库只校验它落在<b>受支持的值类型白名单</b>内（不在则构建期抛 <c>Raw 值类型</c>），
        /// <b>不对照</b>片段文本去核对二者是否真的相符 —— 那件事只能由写这段 SQL 的人负责。
        /// <list type="bullet">
        /// <item>谓词位（Where / Having / Join ON）<b>写错会被编译器拦下</b> —— 这些位置要求 <c>bool</c>。</item>
        /// <item>值位（Select / OrderBy / Set）<b>编译器拦不住</b>，请自己核对列与函数的返回类型。</item>
        /// <item><c>T</c> 无法从实参推断，因此<b>必须显式手写</b>（与 jOOQ / NHibernate 等一致）。</item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>白名单外的 <c>T</c></b>（构建期抛）：<c>char</c>、容器（<c>IEnumerable&lt;T&gt;</c> 等）、
        /// 自定义类、<c>uint</c> / <c>ulong</c> / <c>byte</c>。口径与 <c>TypeRegistry</c> 一致，
        /// 另加 <c>DateTimeOffset</c> 与 <c>TimeSpan</c>。
        /// </para>
        /// <para>
        /// <b>参数</b>：一律用 <see cref="Param(string, object)"/> 构造载体，名字由载体给出、片段里写成 <c>@名字</c>；
        /// 值<b>照常参数化</b>（走 <c>ParamNode</c> 绑定，不是拼字符串）。
        /// 实参类型固定为 <c>ParamNode</c> ⇒ 裸值 / 混装写法在<b>编译期</b>就报 <c>CS1503</c>。
        /// </para>
        /// <para>
        /// <b>⚠️ 片段是「方言专有文本」，本库不做任何跨方言翻译。</b>
        /// 片段里若要引用外层列，必须按目标方言的引号风格手写限定名
        /// （SQL Server <c>[x].[Id]</c>、PostgreSQL / Oracle / SQLite <c>"x"."Id"</c>、MySQL <c>`x`.`Id`</c>），
        /// 其中 <c>x</c> 是 lambda 参数名（即表别名）。因此同一条片段通常只对一种方言成立；
        /// 需要跨方言时请改用受支持的能力，或整条语句走 <c>db.Ado.SqlQuery</c>。
        /// </para>
        /// <para>
        /// <b>好例</b>（片段与类型相符；需要跨方言时改用受支持的能力）：
        /// <code>
        /// // 1) 谓词位：泛型实参必须是 bool，片段返回布尔值
        /// .Where(x =&gt; Sql.Raw&lt;bool&gt;("x.Qty &gt; @n", Sql.Param("n", 5)))
        ///
        /// // 2) 值位：泛型实参与片段实际返回的类型一致
        /// .Select(x =&gt; Sql.Raw&lt;decimal&gt;("(SELECT AVG(qty) FROM t_order)"))
        ///
        /// // 3) 跨方言字符串拼接：用 Sql.Func.Concat（库已收录、五家各译），
        /// //    不要手写 "@a + @b"（见坏例）
        /// .Where(x =&gt; Sql.Func.Length(Sql.Func.Concat(
        ///     Sql.Raw&lt;string&gt;("@a", Sql.Param("a", "x")),
        ///     Sql.Raw&lt;string&gt;("@b", Sql.Param("b", "y")))) &gt; 5)
        /// </code>
        /// </para>
        /// <para>
        /// <b>坏例</b>（本库<b>不会</b>报错，错在数据库侧：换方言即报错，或更危险地静默算错）：
        /// <para>
        /// ⚠️ 注意区分两件事：<b>C# 的 <c>+</c> 拼接</b>（<c>x.A + x.B</c>）会被翻译期识别并翻成
        /// <c>CONCAT</c>（见 <c>Sql.Func.Concat</c>）；但<b>片段里的 <c>+</c> 文本</b>是原生 SQL，
        /// 原样发出去 —— 下面这条错的就是后者。
        /// </para>
        /// <code>
        /// // ✗ "@a + @b" 不是通用字符串拼接 —— 只有 SQL Server 把它当拼接。
        /// //   真库实测：SQLite / MySQL 静默按数值加法算（'xy' → 0，不报错但结果是错的），
        /// //             PostgreSQL 报 operator does not exist: text + text，
        /// //             Oracle 报 ORA-01722: invalid number。
        /// .Where(x =&gt; Sql.Func.Length(Sql.Raw&lt;string&gt;("@a + @b",
        ///     Sql.Param("a", "x"), Sql.Param("b", "y"))) &gt; 5)
        ///
        /// // ✗ 列引用按方言手写引号 ⇒ 这一条只对 SQL Server 成立，换家即语法错。
        /// .Select(x =&gt; Sql.Raw&lt;decimal&gt;("dbo.Fn_Score([x].[lot_no])"))
        /// </code>
        /// </para>
        /// <para>
        /// <b>渲染形态一律带括号</b>：<c>( 片段 )</c> —— 否则
        /// <c>x.A == 1 &amp;&amp; Sql.Raw&lt;bool&gt;("B = 2 OR C = 3")</c> 会因运算符优先级<b>静默改变语义</b>。
        /// </para>
        /// <para>
        /// 片段文本 / 值类型 / 实参形态 / 载体名 / 占位符与载体的对应关系都在<b>构建期</b>校验，不合法即抛
        /// （见 <c>SqlExpressionTranslator.BuildRaw</c>），不会渲染出半成品 SQL。
        /// </para>
        /// </summary>
        /// <typeparam name="T">片段的值类型，由调用方保证与实际返回类型一致（谓词位须为 <c>bool</c>）。</typeparam>
        /// <param name="fragment">片段文本，须是编译期常量字符串。</param>
        /// <param name="parameters">片段里 <c>@名字</c> 占位对应的参数载体（<see cref="Sql.Param(string, object)"/> 的产物）。</param>
        public static T Raw<T>(string fragment, params ParamNode[] parameters)
        {
            throw RawMisuse<T>();
        }

        private static bool CompareThrow()
        {
            throw new InvalidOperationException(
                "Sql.Gt/Gte/Lt/Lte 只能在查询表达式里使用（如 .Where(x => Sql.Gt(x.Amount, 100))）。"
                + "它是表达式树标记，运行期被调用说明误用。");
        }

        private static Exception RawMisuse<T>()
        {
            return new InvalidOperationException(
                "Sql.Raw<T> 只能在查询表达式里使用"
                + "（如 .Select(x => Sql.Raw<decimal>(\"dbo.Fn_Score(x.Id)\"))，"
                + "或 .Where(x => Sql.Raw<bool>(\"x.Qty > @n\", Sql.Param(\"n\", 5)))）。"
                + "它是表达式树标记，不是可运行的方法——运行期被调用说明误用。");
        }
    }

    /// <summary>
    /// 类型转换的中间态（主计划 §4.14.2）：未绑定目标类型的 CAST 表达式。
    /// <para>
    /// 只作为 <c>Sql.Func.Cast(x)</c> 的返回值出现，用户必须调 <c>.As&lt;T&gt;()</c> 定型
    /// 才能让它成为可参与投影的值。本身是表达式树标记（运行期被调用即抛）。
    /// 目标类型 <c>T</c> 由翻译器从 <c>.As&lt;T&gt;()</c> 的泛型实参还原，交给 provider 映射为 SQL 类型关键词。
    /// </para>
    /// <para>
    /// 三个重载分别对应「不给尺寸 / 给长度或精度 / 给精度与标度」：
    /// <c>As&lt;string&gt;()</c>、<c>As&lt;string&gt;(1000)</c>、<c>As&lt;decimal&gt;(18, 4)</c>。
    /// 长度与精度<b>只有 string 与 decimal 接受</b>，且必须是编译期字面量；
    /// 其余类型带参数在构建期抛（不静默忽略——项目铁律）。
    /// </para>
    /// </summary>
    public sealed class SqlCastExpr
    {
        /// <summary>显式定型：把中间态包成 <c>T</c>，目标类型由泛型实参给出。</summary>
        public T As<T>()
        {
            throw CastExprMisuse();
        }

        /// <summary>
        /// 显式定型并给出尺寸：<c>string</c> 传长度，<c>decimal</c> 传精度。
        /// <para>
        /// 递归 CTE 的字符串/路径列<b>必须</b>用本重载定长，否则锚点与递归成员的类型不一致
        /// （SQL Server / MySQL 报 Types don't match between the anchor and the recursive part）。
        /// </para>
        /// </summary>
        /// <param name="lengthOrPrecision">字符串长度或 decimal 精度，必须为正的编译期字面量。</param>
        public T As<T>(int lengthOrPrecision)
        {
            throw CastExprMisuse();
        }

        /// <summary>
        /// 显式定型并给出精度与小数位数（仅 <c>decimal</c>）。
        /// </summary>
        /// <param name="precision">精度（总位数），必须为正的编译期字面量。</param>
        /// <param name="scale">小数位数，必须 ≥ 0 且 ≤ 精度。</param>
        public T As<T>(int precision, int scale)
        {
            throw CastExprMisuse();
        }

        private static Exception CastExprMisuse()
        {
            return new InvalidOperationException(
                "SqlCastExpr.As<T>() 只能在查询表达式里使用。它是表达式树标记，运行期被调用说明误用。");
        }
    }
}
