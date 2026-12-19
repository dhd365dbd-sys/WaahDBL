using WaahDBL.Metadata;

namespace WaahDBL.Dialect.Tests
{
    /// <summary>
    /// 防线测试专用实体。与 <see cref="PpLotDetail"/> 分开，
    /// 避免为测试防线而改动金样实体的列顺序（金样对列顺序敏感）。
    /// </summary>
    [Table("GuardProbe")]
    public class GuardProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>用于验证「裸布尔作条件」的位置语义（V67 起译成 <c>col = @p0</c>）。</summary>
        public bool IsActive { get; set; }

        public string Name { get; set; }

        /// <summary>可空类型，用于验证与 null 做大小比较被否决。</summary>
        public int? OptionalSeq { get; set; }
    }
}
