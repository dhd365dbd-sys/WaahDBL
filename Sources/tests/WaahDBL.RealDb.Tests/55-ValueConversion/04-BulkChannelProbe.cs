using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ValueConversion
{
    /// <summary>
    /// <b>原生批量通道 × 值转换器：改类型也生效</b>（P37 的历史 + D350 的修正）。
    /// <para>
    /// 实测背景（2026-11-15，SQL Server 真库，实体 <c>decimal 5.00</c> / 列 <c>int</c> / 转换器 分↔元）：
    /// </para>
    /// <list type="table">
    /// <item><term>单行 <c>Execute()</c></term><description>库里 <c>500</c> ✓</description></item>
    /// <item><term>多行 <c>ExecuteBulk(ForceMultiRow)</c></term><description>库里 <c>600</c> ✓</description></item>
    /// <item><term>原生 <c>ExecuteBulk(ForceBulkCopy)</c></term><description><b>库里 <c>7</c></b> ✗ —— 应为 700，且不报错</description></item>
    /// </list>
    /// <para>
    /// 当时只能<b>构建期否决</b>（<c>ConverterBulkGuard</c>）。D341/D342/D350/D358 把 5 家 provider
    /// 的取值统一收口到 <c>BulkValueNormalizer.Normalize(column, value)</c>、列类型统一取
    /// <c>ProviderType</c> 之后，<b>否决已删除</b>，原生通道按列应用转换器。
    /// </para>
    /// <para>
    /// 本组锁三件事：① 原生通道上改类型转换器写出的值正确；② 与单行/多行 VALUES 一致；
    /// ③ 无转换器列的对照组仍照常走原生通道（把「修好转换器」与「把通道弄坏」分开）。
    /// </para>
    /// </summary>
    public class VcBulkChannelGuardTests
    {
        private const string DdlDrop =
            "IF OBJECT_ID('[waahdbltest].[vc_bulk]') IS NOT NULL DROP TABLE [waahdbltest].[vc_bulk]";

        private const string DdlCreate =
            "CREATE TABLE [waahdbltest].[vc_bulk] ([id] int NOT NULL PRIMARY KEY, [amount] int NOT NULL)";

        /// <summary>
        /// <b>原生通道 + 改类型转换器 ⇒ 现在能写入</b>（D350）。
        /// <para>
        /// <b>修前</b>：此用例断言「抛」，因为 <c>RenderColumnType</c> 用 <c>ClrType</c> ——
        /// <c>decimal</c> 列建成 <c>decimal(18,6)</c> 而值是 <c>500</c>（int，分），
        /// 类型错位会静默错值，所以干脆拒绝。
        /// </para>
        /// <para>
        /// <b>修后</b>：<c>RenderColumnType</c> 改用 <c>ProviderType</c> ⇒ staging 列是 <c>int</c>，
        /// 值 <c>500</c> 原样落库。这条用例从「否决」翻转成「写入并校验值」——
        /// <b>而且它是 SQL Server 真库</b>，能验证 staging 列类型（SQLite 动态类型测不出，见
        /// <c>BulkTypeChangingConverterTests</c> 的边界说明）。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 原生批量通道_改类型转换器_现在能写入()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    db.InsertInto<VcBulkProbe>()
                        .Values(new List<VcBulkProbe>
                        {
                            new VcBulkProbe { Id = 1, Amount = 5.00m },
                            new VcBulkProbe { Id = 2, Amount = 0.99m },
                        })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });

                    // 库里是「分」：5.00 元 → 500；0.99 元 → 99。
                    Assert.Equal(500L, Convert.ToInt64(db.Ado.ExecuteScalar(
                        "SELECT amount FROM [waahdbltest].[vc_bulk] WHERE id = 1")));

                    Assert.Equal(99L, Convert.ToInt64(db.Ado.ExecuteScalar(
                        "SELECT amount FROM [waahdbltest].[vc_bulk] WHERE id = 2")));

                    // 两行都在（批量不是「只写第一行」）。
                    Assert.Equal(2, Convert.ToInt32(db.Ado.ExecuteScalar(
                        "SELECT COUNT(*) FROM [waahdbltest].[vc_bulk]")));
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }

        /// <summary>
        /// 出路验证：<c>ForceMultiRow</c> 走参数绑定 ⇒ 与单行写入写同一个值（<b>500 分</b>）。
        /// <para>
        /// 这条是「否决不能只否决」的证明 —— 用户按报错照做就能拿到正确结果。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 出路_多行VALUES_转换器生效()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    db.InsertInto<VcBulkProbe>()
                        .Values(new List<VcBulkProbe>
                        {
                            new VcBulkProbe { Id = 1, Amount = 5.00m },
                        })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow });

                    Assert.Equal(500, Convert.ToInt32(db.Ado.ExecuteScalar(
                        "SELECT [amount] FROM [waahdbltest].[vc_bulk] WHERE [id] = 1")));
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }

        /// <summary>
        /// 对照组：<b>同一张表、同一个 int 列</b>，实体属性就是 <c>int</c>（无转换器）——
        /// 原生通道照常工作。
        /// <para>
        /// 它的作用是把否决钉在「转换器」上：证明不是原生通道坏了、也不是表建错了。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.SqlServer)]
        public void 对照_无转换器列走原生通道_正常()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.SqlServer))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    db.InsertInto<VcBulkNoConvProbe>()
                        .Values(new List<VcBulkNoConvProbe>
                        {
                            new VcBulkNoConvProbe { Id = 1, Amount = 500 },
                        })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });

                    Assert.Equal(500, Convert.ToInt32(db.Ado.ExecuteScalar(
                        "SELECT [amount] FROM [waahdbltest].[vc_bulk] WHERE [id] = 1")));
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }
    }

    /// <summary>带转换器的批量实体：库里 <c>int</c> 存“分”，程序里 <c>decimal</c> 是“元”。</summary>
    [Table("vc_bulk", Schema = "waahdbltest")]
    public class VcBulkProbe
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "amount")]
        [ValueConverter(typeof(VcCentsConverter))]
        public decimal Amount { get; set; }
    }

    /// <summary>对照组实体：同一张表、同一个列，但属性就是 <c>int</c>（不声明转换器）。</summary>
    [Table("vc_bulk", Schema = "waahdbltest")]
    public class VcBulkNoConvProbe
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "amount")]
        public int Amount { get; set; }
    }
}
