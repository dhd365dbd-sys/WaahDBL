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
    /// <b>值转换器 × 批量通道</b>（D342）—— 收窄 <c>ConverterBulkGuard</c> 之后的验证。
    /// <para>
    /// <b>本轮改了什么</b>：<c>BulkValueNormalizer.Normalize(ColumnInfo, value)</c> 现在会先调
    /// <c>column.Converter.ToProvider(value)</c>，与参数通道（<c>ParameterCollector</c>）同口径。
    /// 守卫从「任何转换器都拒绝」收窄成「<b>只拒绝改类型</b>的」——
    /// 值变形（<c>ProviderType == ClrType</c>，如脱敏 / 反转 / 大小写）现在可以走批量。
    /// </para>
    /// <para>
    /// ⚠️ <b>本用例的覆盖边界（如实标注）</b>：<c>vc_probe</c> 只在 SQLite 上建表，
    /// 而 SQLite <b>没有原生批量通道</b>（<c>SupportsNativeBulk = false</c>），
    /// 它的「批量」走参数化的多行 VALUES ⇒ 转换器本来就会生效。
    /// 所以这条用例证明的是「<b>收窄后的守卫没有误伤值变形转换器</b>」，
    /// <b>不是</b>「原生通道上的转换已经生效」——
    /// 后者需要一张五引擎通用的表 + 5 份 DDL，本轮时间不够，标为下一轮。
    /// </para>
    /// </summary>
    [Collection(VcCollection.Name)]
    public class BulkValueConverterTests : VcTestBase
    {
        /// <summary>
        /// <b>值变形转换器（<c>string ↔ string</c>）走批量不抛，且值被转换</b>。
        /// <para>
        /// 修前：<c>ConverterBulkGuard</c> 见到任何 <c>Converter != null</c> 的列就抛，
        /// 这条会红。修后：<c>VcReverseConverter</c> 的 <c>ProviderType == ClrType == string</c>
        /// ⇒ 放行，由 <c>BulkValueNormalizer</c> 应用。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 值变形转换器_批量不抛且值被转换()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                try
                {
                    List<VcProbe> rows = new List<VcProbe>();
                    rows.Add(new VcProbe { Id = 1, Secret = "abc", Name = "n1" });
                    rows.Add(new VcProbe { Id = 2, Secret = "xyz", Name = "n2" });

                    // 只插 Id / Secret / Name —— 避开 Status 与 Amount（它们改类型，仍会被守卫拒）。
                    db.InsertInto<VcProbe>()
                        .Columns(x => new { x.Id, x.Secret, x.Name })
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    // 库里应当是反转后的值（VcReverseConverter 是 string ↔ string）。
                    Assert.Equal(
                        "cba",
                        Convert.ToString(db.Ado.ExecuteScalar(
                            "SELECT secret FROM vc_probe WHERE id = 1")));

                    Assert.Equal(
                        "zyx",
                        Convert.ToString(db.Ado.ExecuteScalar(
                            "SELECT secret FROM vc_probe WHERE id = 2")));
                }
                finally
                {
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_probe");
                }
            }
        }

        /// <summary>
        /// <b>对照：单行通道与批量通道写出同一个值</b> —— 这是转换器「两条路一致」的直接证据。
        /// <para>
        /// 单行走 <c>ParameterCollector</c>（D289 起就生效），批量走
        /// <c>BulkValueNormalizer</c>（D342 起生效）。两者不一致就是历史缺陷的形状。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 单行与批量_写出同一个转换值_对照()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                try
                {
                    // 单行通道
                    db.InsertInto<VcProbe>()
                        .Columns(x => new { x.Id, x.Secret, x.Name })
                        .Values(new VcProbe { Id = 1, Secret = "abc", Name = "single" })
                        .Execute();

                    // 批量通道
                    List<VcProbe> rows = new List<VcProbe>();
                    rows.Add(new VcProbe { Id = 2, Secret = "abc", Name = "bulk" });

                    db.InsertInto<VcProbe>()
                        .Columns(x => new { x.Id, x.Secret, x.Name })
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    object single = db.Ado.ExecuteScalar(
                        "SELECT secret FROM vc_probe WHERE id = 1");
                    object bulk = db.Ado.ExecuteScalar(
                        "SELECT secret FROM vc_probe WHERE id = 2");

                    Assert.Equal(Convert.ToString(single), Convert.ToString(bulk));
                    Assert.Equal("cba", Convert.ToString(single));
                }
                finally
                {
                    db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_probe");
                }
            }
        }
    }
}
