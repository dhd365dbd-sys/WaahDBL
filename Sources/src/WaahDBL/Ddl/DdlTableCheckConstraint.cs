namespace WaahDBL.Ddl
{
    /// <summary>
    /// 建表时内联的表级检查约束（D376）。列级 CHECK 请用 <see cref="DdlColumn.Check"/> ——
    /// 后者<b>没有名字</b>，数据库自动命名，事后无法按名删除。
    /// <para>
    /// <b>为什么要有表级这一条</b>：列级 CHECK 只能引用自己那一列，而「交叉列」条件
    /// （<c>end_date &gt; start_date</c>、<c>shipped_at IS NULL OR status = 'shipped'</c>）
    /// 只能写成表级。而且只有表级能命名 —— 名字是事后 <c>DROP CONSTRAINT</c> /
    /// <c>RENAME CONSTRAINT</c> 唯一的定位手段。
    /// </para>
    /// <para>
    /// <b>SQLite 是半支持</b>：建表文本里接受 <c>CONSTRAINT 名字 CHECK (…)</c> 并保留，
    /// 但 SQLite 不支持 <c>ALTER TABLE DROP CONSTRAINT</c>，名字<u>没有兑现的场所</u>。
    /// 本库照渲染（语法合法、不丢信息），与 <see cref="DdlTable.PrimaryKeyName"/> 同一处理。
    /// </para>
    /// </summary>
    public sealed class DdlTableCheckConstraint
    {
        /// <summary>
        /// 约束名（裸名）。<c>null</c> / 空 = 由方言生成 <c>CK_&lt;表名&gt;</c>。
        /// <para>
        /// <b>一条表上要加多条 CHECK 时必须显式命名</b>：默认名只带表名，第二条会与第一条撞名，
        /// 数据库报「约束已存在」。这种「不命名就一定失败」的情形由
        /// <c>DdlDefinitionGuard</c> 在构建期拦（见 <c>ValidateCheckConstraints</c>）。
        /// </para>
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// 检查表达式，<b>原样 SQL</b>，渲染为 <c>CHECK (&lt;原文&gt;)</c>。
        /// 给的是括号里的那一段（<c>qty &gt; 0</c>），不是整条 <c>CHECK (…)</c>。
        /// <para>
        /// 与 <see cref="DdlColumn.Check"/> / 事后 <c>AddCheckConstraint</c> 同一口径：
        /// 本库不改写、不加引用符。列名须与建表时一致 —— 建表走 <c>QuoteIdentifier</c>，
        /// Oracle 上列实际叫 <c>"qty"</c>，表达式里写裸 <c>qty</c> 会 ORA-00904（D371 的坑）。
        /// </para>
        /// </summary>
        public string Expression { get; set; }
    }
}
