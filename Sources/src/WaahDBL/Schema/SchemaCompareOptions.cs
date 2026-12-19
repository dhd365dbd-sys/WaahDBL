using System.Collections.Generic;
using WaahDBL.Ddl;

namespace WaahDBL.Schema
{
    /// <summary>
    /// <see cref="SchemaApi.CompareEntity{T}"/> 的比较口径（D366）。
    /// <para>
    /// <b>只报告，不修改数据库。</b>本类只决定比什么，不产生任何 DDL。
    /// </para>
    /// <para>
    /// 实体元数据里没有索引声明，所以期望索引必须通过 <see cref="Indexes"/> 显式给出；
    /// 传 <c>null</c>（默认）时<b>跳过索引比较</b>，但比对结果里仍会带出数据库上的实际索引。
    /// 传空列表表示「期望没有索引」，数据库上所有手工索引都会报为多余。
    /// </para>
    /// <para>
    /// <b>索引列的方向（ASC/DESC）参与比较</b>（D368）：<see cref="DdlIndexColumn"/> 带
    /// <see cref="DdlIndexColumn.Descending"/>，比对时逐列比对方向。
    /// </para>
    /// <para>
    /// <b>表达式键与前缀长度（D390）</b>：<see cref="DdlIndexColumn.Expression"/> 与
    /// <see cref="DdlIndexColumn.PrefixLength"/> 参与比较。表达式两边按归一化文本比
    /// （忽略空白 / 标识符引号 / 大小写 / 外层括号与 PostgreSQL <c>::type</c> 标注），
    /// 前缀长度逐位相等。SQLite 的表达式键读不回原文 ⇒ 判不同（不假装相等）。
    /// </para>
    /// <para>
    /// <b>Oracle 的 DESC 索引（D390 起读得回）</b>：它登记为 <c>FUNCTION-BASED NORMAL</c>
    /// （键列是 <c>SYS_NC…</c>），目录读回后还原为列键 + 降序，与其余四家同口径比较。
    /// </para>
    /// </summary>
    public sealed class SchemaCompareOptions
    {
        /// <summary>
        /// 期望的索引。<c>null</c> = 不比较索引；空列表 = 期望没有索引。
        /// </summary>
        public IList<DdlIndex> Indexes { get; set; }

        /// <summary>数据库里多出来的列是否算差异（默认算）。</summary>
        public bool IgnoreExtraColumns { get; set; }

        /// <summary>数据库里多出来的索引是否算差异（默认算，仅在 <see cref="Indexes"/> 非 null 时生效）。</summary>
        public bool IgnoreExtraIndexes { get; set; }

        /// <summary>是否比较列类型（默认比较）。</summary>
        public bool CompareTypes { get; set; }

        /// <summary>
        /// 创建默认口径：比较列（含类型）、主键；不比较索引。
        /// </summary>
        public SchemaCompareOptions()
        {
            CompareTypes = true;
        }
    }
}
