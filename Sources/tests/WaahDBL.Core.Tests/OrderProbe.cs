using System;
using WaahDBL.Metadata;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 核心查询测试实体。刻意带日期列与可空列，覆盖投影/聚合/日期函数/DISTINCT 的测试面。
    /// </summary>
    [Table("t_order", Schema = "dbo")]
    public class OrderProbe
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "lot_no", Length = 50)]
        public string LotNo { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }

        [Column(Name = "created_at")]
        public DateTime CreatedAt { get; set; }

        [Column(Name = "status")]
        public string Status { get; set; }
    }
}
