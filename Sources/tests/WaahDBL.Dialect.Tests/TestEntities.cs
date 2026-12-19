using System;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect.Tests
{
    /// <summary>
    /// 测试实体。刻意采用 V15 §2.1 的示例形状（工厂表命名 + 架构前缀），
    /// 因为这类命名正是"表名/列名恒等、不猜任何约定"这条设计原则的由来。
    /// </summary>
    [Table("tb_PP_Lotdetail", Schema = "dbo")]
    public class PpLotDetail
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public long Id { get; set; }

        // 组合唯一：分组内必须至少两列，故 LotNo 与 Seq 共用 uk_lot_seq。
        [Column(Name = "lot_no", Length = 50, UniqueGroup = "uk_lot_seq")]
        public string LotNo { get; set; }

        [Column(IsUnique = true)]
        public string Barcode { get; set; }

        [Column(UniqueGroup = "uk_lot_seq")]
        public int Seq { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }

        [Column(Name = "created_at")]
        public DateTime CreatedAt { get; set; }

        /// <summary>被排除的列——不应出现在任何生成的 SQL 里。</summary>
        [Column(IsIgnore = true)]
        public string TempTag { get; set; }

        /// <summary>无 setter 且无特性 = 计算属性，应被自动跳过。</summary>
        public string DisplayName
        {
            get { return LotNo + "-" + Seq; }
        }
    }

    /// <summary>
    /// 极简实体（2 列），供跨方言对照测试使用——
    /// 五方言并排比对时，金样越短，差异点越容易被一眼看见。
    /// </summary>
    [Table("tiny", Schema = "dbo")]
    public class TinyProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "lot_no", Length = 50)]
        public string LotNo { get; set; }
    }

    /// <summary>
    /// 极简实体（含日期/金额列），供标量函数（日期时间/数学/CAST/格式化）跨方言测试使用。
    /// </summary>
    [Table("f", Schema = "dbo")]
    public class FuncProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "code")]
        public string Code { get; set; }

        [Column(Name = "amt")]
        public decimal Amt { get; set; }

        [Column(Name = "created_at")]
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>
    /// 多表 DML 测试主表（订单）。
    /// </summary>
    [Table("t_order", Schema = "dbo")]
    public class DmlOrderProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "status", Length = 50)]
        public string Status { get; set; }
    }

    /// <summary>
    /// 多表 DML 测试关联表（明细）。
    /// </summary>
    [Table("t_detail", Schema = "dbo")]
    public class DmlDetailProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "order_id")]
        public int OrderId { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }
    }

    /// <summary>
    /// 多表 DML 测试的第三张表（行项目）。
    /// <para>
    /// 用于三表连接与「首跳 INNER + 后续跳 LEFT」场景（V55）——
    /// 两表形态下 JOIN 链只有第 0 跳，撑不起"后续跳的连接类型"这条判据。
    /// </para>
    /// </summary>
    [Table("t_line", Schema = "dbo")]
    public class DmlLineProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "order_id")]
        public int OrderId { get; set; }

        [Column(Name = "code", Length = 50)]
        public string Code { get; set; }
    }

    /// <summary>
    /// UPSERT 测试实体（V70）：复合主键（非自增）+ 两个普通列。
    /// <para>
    /// 复合主键刻意不设自增，让「冲突键推断 = 主键」与「插入列排除自增列」两条路径可分离验证：
    /// 主键列参与插入（非自增），而 WhenMatched 省略时它们会被排除在更新清单外。
    /// </para>
    /// </summary>
    [Table("tb_UpsertProbe", Schema = "dbo")]
    public class UpsertProbe
    {
        [Column(Name = "lot_no", IsPrimary = true, Length = 50)]
        public string LotNo { get; set; }

        [Column(IsPrimary = true)]
        public int Seq { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }

        [Column(Name = "remark", Length = 200)]
        public string Remark { get; set; }
    }

    /// <summary>
    /// UPSERT 测试实体（V70）：无主键，专测「无主键且未显式 On 时抛异常」。
    /// </summary>
    [Table("tb_NoKeyProbe", Schema = "dbo")]
    public class NoKeyProbe
    {
        [Column(Name = "lot_no", Length = 50)]
        public string LotNo { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }
    }
}
