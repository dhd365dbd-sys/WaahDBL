using WaahDBL.Ddl;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 可选<b>列类型比对</b>能力接口（D366）：由方言自己判断「期望的 CLR / DbType 映射」
    /// 与「目录读出的实际类型」是否等价。
    /// <para>
    /// <b>为什么不让核心层比字符串</b>：<c>varchar</c> / <c>character varying</c>、
    /// <c>datetime2</c> / <c>datetime2(7)</c>、<c>NUMBER(10)</c> / <c>NUMBER(10,0)</c>
    /// 这类别名与默认精度只有方言知道；用 <c>StartsWith</c> 猜会把「不同」判成「相同」，
    /// 属于按文本猜语义（P-05）。宁可让方言给确定答案，也不做启发式。
    /// </para>
    /// <para>
    /// 未实现本接口的第三方 provider 不会让 <c>CompareEntity</c> 失败：核心层会跳过类型比对，
    /// 并在结果里标记 <see cref="Schema.SchemaComparison.TypeComparisonAvailable"/> 为 false。
    /// </para>
    /// </summary>
    public interface IDdlColumnTypeDialect
    {
        /// <summary>把期望列渲染成该方言的 SQL 类型文本（与建表时同一套映射）。</summary>
        /// <param name="column">期望列。</param>
        /// <returns>SQL 类型文本。</returns>
        string RenderColumnType(DdlColumn column);

        /// <summary>判断期望列的类型与实际目录列是否等价。</summary>
        /// <param name="expected">期望列。</param>
        /// <param name="actual">目录读出的实际列。</param>
        /// <returns>等价返回 true。</returns>
        bool ColumnTypeMatches(DdlColumn expected, TableColumnDefinition actual);
    }
}
