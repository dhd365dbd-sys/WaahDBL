using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>只读视图不得作 DML 目标</b>（B54 / D328）。
    /// <para>
    /// <c>[Table(ReadOnly = true)]</c> 承诺「一切 DML 在构建期抛」（V15 §4.3），
    /// 但此前 <see cref="TableInfo.ReadOnly"/> <b>只有定义、没有消费点</b> ——
    /// 5 个 DML 入口全都直接 <c>MetadataCache.Get</c> 就开干，
    /// <c>db.InsertInto&lt;ReadOnlyProbe&gt;()…Execute()</c> 会照常渲染并发出
    /// <c>INSERT INTO [v_report] (…)</c>。
    /// </para>
    /// <para>
    /// <b>后果按严重度递增</b>：视图上 INSERT 五家都报错（响，但离成因很远）；
    /// 带 <c>INSTEAD OF</c> 触发器的视图（SS / Oracle）会<b>真的写入</b>；
    /// <c>Truncate</c> 是 DDL，MySQL / Oracle 上还会<b>隐式提交用户的事务</b>。
    /// </para>
    /// <para>
    /// ★ 收口在一个方法里，而不是 5 个 builder 各写一遍 —— 这是 P-01 的唯一解。
    /// </para>
    /// </summary>
    internal static class ReadOnlyTargetGuard
    {
        /// <summary>
        /// 目标表是只读视图时抛 <see cref="NotSupportedException"/>（构建期，一条 SQL 都不发）。
        /// </summary>
        /// <param name="dialect">当前方言（只用于报文）。</param>
        /// <param name="table">目标表的元数据。</param>
        /// <param name="operation">操作名（<c>INSERT</c> / <c>UPDATE</c> / <c>DELETE</c> / <c>UPSERT</c> / <c>TRUNCATE</c>）。</param>
        internal static void EnsureWritable(IDialect dialect, TableInfo table, string operation)
        {
            if (table == null || !table.ReadOnly)
            {
                return;
            }

            throw new NotSupportedException(
                "实体 " + table.EntityType.Name + " 映射的是只读视图 \"" + table.FullName
                + "\"（[Table(ReadOnly = true)]），" + operation + " 在构建期被拒绝。"
                + "本库不把它发出去的原因：视图上的 " + operation + " 在多数方言上直接报错（报错点离成因很远），"
                + "带 INSTEAD OF 触发器的视图（SQL Server / Oracle）会<b>真的写入</b>，"
                + "而 TRUNCATE 是 DDL —— MySQL / Oracle 上还会隐式提交你的事务。"
                + "出路：① 确实要写就用真正的表实体；② 这个实体只用于查询，去掉写入调用；"
                + "③ 如果它其实是可写视图，去掉 [Table(ReadOnly = true)]。",
                operation + " 只读视图",
                dialect != null ? dialect.Name : null,
                null);
        }
    }
}
