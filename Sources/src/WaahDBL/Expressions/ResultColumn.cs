using System;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// <b>一个 SELECT 输出列</b>的形状（列名 + CLR 类型）—— 集合运算列结构校验的唯一判据。
    /// <para>
    /// <b>为什么不能用「结果类型的可写属性集」代替它</b>：那个集合是<b>类型级</b>的
    /// （<c>TinyProbe</c> 恒有 <c>[Id, LotNo]</c> 两个属性），而实际渲染的列是<b>投影级</b>的
    /// （<c>new TinyProbe { Id = x.Id }</c> 只渲染 1 列）。两者在「部分投影」下必然不等价，
    /// 于是校验会拿「2 == 2」放行一条「1 列 UNION 2 列」的非法 SQL，
    /// 或拿「[Id,LotNo] == [Id,LotNo]」放行一条列义错位的查询（物化时值写进错误属性）。
    /// </para>
    /// <para>
    /// 数据源是投影翻译期产出的 <see cref="WaahDBL.Dialect.ProjectionBinding"/> 表（P28）——
    /// 那里<b>逐列</b>记录了 <c>ColumnIndex</c> / <c>SqlAlias</c> / <c>TargetType</c>，
    /// 是构建期就能拿到的、与实际渲染一致的列清单。
    /// </para>
    /// </summary>
    internal struct ResultColumn
    {
        /// <summary>结果列名（SELECT 的别名；集合运算的 ORDER BY 与物化都按它对齐）。</summary>
        internal string Name;

        /// <summary>该列的 CLR 类型（<b>用户声明侧</b>的类型，可空性以它为准）。</summary>
        internal Type ClrType;

        /// <summary>投影绑定里的列序号（去重后，0 起）—— 用于按序排布，不参与比较。</summary>
        internal int Ordinal;

        internal ResultColumn(string name, Type clrType, int ordinal)
        {
            Name = name;
            ClrType = clrType;
            Ordinal = ordinal;
        }

        /// <summary>形如 <c>Id(int)</c>，仅用于异常报文。</summary>
        internal string Describe()
        {
            return (Name ?? "<无别名>") + "(" + (ClrType == null ? "?" : ClrType.Name) + ")";
        }
    }
}
