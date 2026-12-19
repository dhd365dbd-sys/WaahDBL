namespace WaahDBL.Ddl
{
    /// <summary>
    /// 索引键列（D368）：列名或表达式 + 方向；D381 起还带前缀长度。
    /// <c>db.Ddl.CreateIndex</c> 与
    /// <see cref="WaahDBL.Schema.SchemaCompareOptions.Indexes"/> 共用这一形态。
    /// <para>
    /// <b>为什么方向必须显式表达</b>：索引的方向会改变 B 树里键的物理顺序，
    /// 决定 <c>ORDER BY … DESC</c> 能否走进索引、以及 <c>LIMIT n</c> 取到的是最大值还是最小值。
    /// 「只写列名」等于把 <c>ASC</c> 当默认值，而各库该默认值一致 —— 所以写侧不写 ASC，
    /// 见 <see cref="DdlIndex"/>。
    /// </para>
    /// </summary>
    public sealed class DdlIndexColumn
    {
        /// <summary>列名（裸名，渲染时按方言加引用符）。与 <see cref="Expression"/> 二选一。</summary>
        public string Name { get; set; }

        /// <summary>
        /// 索引键的表达式，<b>原样 SQL</b>（如 <c>lower(email)</c>、<c>amount + 1</c>）。
        /// 与 <see cref="Name"/> 二选一，<b>外层括号不要自己写</b> —— 由渲染器按方言补。
        /// <para>
        /// <b>为什么需要它</b>：查询写成 <c>WHERE lower(email) = ?</c> 时，
        /// 建在 <c>email</c> 上的普通索引<b>用不上</b>，只能全表扫。
        /// 要么改查询（丢掉可读性），要么建表达式索引 —— 这就是那唯一的出口。
        /// </para>
        /// <para>
        /// <b>各家语法</b>：PostgreSQL <c>((expr))</c>、MySQL 8.0.13+ <c>((expr))</c>、
        /// Oracle <c>(expr)</c>、SQLite <c>(expr)</c>。
        /// <b>SQL Server 不支持</b>（它要求先建计算列，再对计算列建索引 ——
        /// 而本库的列模型没有「计算列」这一形态），所以 SQL Server 的渲染器<b>直接抛</b>。
        /// </para>
        /// <para>
        /// <b>括号层数的责任划分</b>：调用方写 <c>lower(email)</c>，PostgreSQL / MySQL 渲染成
        /// <c>((lower(email)))</c>（这两家的 <c>CREATE INDEX</c> 把单层括号当成「列名」位置，
        /// 表达式必须有双括号）；Oracle / SQLite 渲染成 <c>(lower(email))</c>。
        /// 用户若自己写外层括号，会得到三层，语法仍然合法但文本难看 —— 校验不拦，只作文档约定。
        /// </para>
        /// <para>
        /// <b>表达式是原样 SQL</b>：不做任何改写、不校验函数是否存在、不校验确定性。
        /// 与 <see cref="DdlIndex.Filter"/> 同一口径 —— 本库不解析 SQL。
        /// </para>
        /// </summary>
        public string Expression { get; set; }

        /// <summary>
        /// 前缀长度（<c>name(10)</c>）。<c>null</c> = 整列进键。
        /// <para>
        /// <b>只有 MySQL 有</b>：它是 MySQL 上给 <c>TEXT</c> / <c>BLOB</c> 列建索引的<b>唯一</b>办法
        /// （整列索引直接报 <c>1170 BLOB/TEXT column used in key specification without a key length</c>）。
        /// 其余四家没有这个语法，渲染器<b>直接抛</b> —— 静默忽略会建出整列索引：
        /// 语句成功，但 <c>TEXT</c> 列那里根本建不出来，或者体积与写放大完全不同。
        /// </para>
        /// <para>
        /// 与 <see cref="Expression"/> <b>不能并存</b>：MySQL 的函数索引不接受前缀长度，
        /// 两者同时给是定义错误，构建期拦。
        /// </para>
        /// </summary>
        public int? PrefixLength { get; set; }

        /// <summary>
        /// 降序。<c>false</c>（默认）= 升序，渲染时<b>不写</b> <c>ASC</c>
        /// （五家默认都是升序，显式写只是噪音）；<c>true</c> 渲染 <c>DESC</c>。
        /// </summary>
        public bool Descending { get; set; }

        /// <summary>构造空列定义（<see cref="Descending"/> 为 false）。</summary>
        public DdlIndexColumn()
        {
        }

        /// <summary>构造指定方向的列定义。</summary>
        /// <param name="name">列名（裸名）。</param>
        /// <param name="descending">是否降序。</param>
        public DdlIndexColumn(string name, bool descending = false)
        {
            Name = name;
            Descending = descending;
        }

        /// <summary>构造「表达式键」的列定义（D381）。</summary>
        /// <param name="expression">原样 SQL 表达式（不带外层括号，如 <c>lower(email)</c>）。</param>
        /// <param name="descending">是否降序。</param>
        /// <returns>表达式键列。</returns>
        public static DdlIndexColumn FromExpression(string expression, bool descending = false)
        {
            return new DdlIndexColumn { Expression = expression, Descending = descending };
        }

        /// <summary>
        /// 返回可读描述：列名形态为「名字 ASC / DESC」，表达式形态为「expr ASC / DESC」，
        /// 前缀形态为「名字(10) ASC / DESC」。
        /// <para>
        /// 与 <c>SchemaApi</c> 的差异报文同口径（D368 的教训：两边拼法不同，
        /// 报文里「期望 a」对「实际 a ASC」会被当成真差异）。
        /// </para>
        /// </summary>
        public override string ToString()
        {
            string body = Expression != null
                ? Expression
                : (PrefixLength.HasValue ? Name + "(" + PrefixLength.Value + ")" : Name);

            return Descending ? body + " DESC" : body + " ASC";
        }
    }
}
