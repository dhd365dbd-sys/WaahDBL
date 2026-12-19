using System;
using WaahDBL.Metadata;

namespace WaahDBL.Core.Tests
{
    /// <summary>元数据映射的正常路径探针。</summary>
    [Table("t_meta", Schema = "dbo")]
    public class MetaProbe
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "col_a", Length = 50)]
        public string A { get; set; }

        [Column(IsUnique = true)]
        public string B { get; set; }

        [Column(UniqueGroup = "g1")]
        public string C { get; set; }

        [Column(UniqueGroup = "g1")]
        public string D { get; set; }

        [Column(IsIgnore = true)]
        public string Ignored { get; set; }

        /// <summary>无 setter 且无特性 = 计算属性，应被自动跳过。</summary>
        public string Computed
        {
            get { return A; }
        }
    }

    /// <summary>表名缺省（= 类名原样，不复数化），且无架构前缀。</summary>
    public class NoAttributeProbe
    {
        public int Id { get; set; }
    }

    /// <summary>视图探针。</summary>
    [Table("v_report", ReadOnly = true)]
    public class ReadOnlyProbe
    {
        public int Id { get; set; }
    }

    /// <summary>类型不在白名单内（TimeSpan 未被 V15 §2.4 收录）。</summary>
    public class UnsupportedTypeProbe
    {
        public int Id { get; set; }

        /// <summary>
        /// 刻意用 <c>char</c>：它在白名单外（V15 §2.4 的 12 项 + D180 的 TimeSpan/DateTimeOffset 之外），
        /// 而 <c>TimeSpan</c> / <c>DateTimeOffset</c> 从 D180 起已经**在**白名单内了。
        /// </summary>
        public char Initial { get; set; }
    }

    /// <summary>标了 [Column] 却没有 public setter——显式声明了却不合法，必须抛而不是静默跳过。</summary>
    public class ReadOnlyColumnProbe
    {
        [Column]
        public string Locked
        {
            get { return "x"; }
        }
    }

    /// <summary>组合唯一分组只剩一列，几乎一定是笔误。</summary>
    public class SingleUniqueGroupProbe
    {
        [Column(UniqueGroup = "solo")]
        public string X { get; set; }
    }
}
