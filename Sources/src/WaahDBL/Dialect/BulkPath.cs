namespace WaahDBL.Dialect
{
    /// <summary>
    /// 批量插入实际走的通道（V72），由 <see cref="BulkResult.PathUsed"/> 承载，
    /// 让调用方观测「到底走了哪条路径」。
    /// </summary>
    public enum BulkPath
    {
        /// <summary>方言原生批量通道（SqlBulkCopy / COPY / 数组绑定）。</summary>
        NativeBulk = 0,

        /// <summary>多行 VALUES（普通 INSERT 的批量形式，与 <c>Execute()</c> 同语义）。</summary>
        MultiRowValues = 1,

        /// <summary>
        /// <b>先灌临时表再合并</b>：<c>SqlBulkCopy</c> 灌 staging，再用 <c>MERGE … OUTPUT</c> 落到目标表。
        /// <para>
        /// ★ 目前<b>只有 SQL Server 的 <see cref="BulkConfig.ReturnIdentity"/></b> 走这条。
        /// 原因：<c>INSERT … OUTPUT</c> 的 OUTPUT 子句<b>不能引用源表别名</b>
        /// （实测报 <c>The multi-part identifier "src.row_no" could not be bound</c>），
        /// 而排序键 <c>row_no</c> 必须从源表带出来 ⇒ 只能借 <c>MERGE</c>（它的 OUTPUT 可引用 USING 源）。
        /// </para>
        /// <para>
        /// 所以它<b>既不是</b> <see cref="NativeBulk"/>（数据不是直接进目标表），
        /// <b>也不是</b> <see cref="MultiRowValues"/>（数据走的是 <c>SqlBulkCopy</c> 而非参数化 INSERT）。
        /// </para>
        /// </summary>
        StagingMerge = 2
    }
}
