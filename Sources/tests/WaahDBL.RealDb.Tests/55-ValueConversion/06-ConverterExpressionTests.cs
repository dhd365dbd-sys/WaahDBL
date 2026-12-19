using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ValueConversion
{
    /// <summary>
    /// <b>带转换器的列：比较能用、算术与聚合必须构建期拒绝</b>（P37）。
    /// <para>
    /// 与 FreeSql / SqlSugar 一致 —— FreeSql 的 MapType 文档原话是
    /// 「仅仅是 CURD 方便，Equals == 判断可以使用，无法实现 + - * / 等操作」。
    /// 差别在出错方式：它们是"悄悄按库侧单位算"，本库改成构建期抛。
    /// </para>
    /// <para>
    /// 这条用<b>元 ×100 ↔ 分</b>：库里存的是分（150），模型侧是元（1.5）。
    /// 只要比较常量没按库侧形状转换，查询就会静默查不到 —— 真库才能钉住这一点。
    /// </para>
    /// </summary>
    [Collection(VcCollection.Name)]
    public class ConverterExpressionTests
    {
        /// <summary>元（模型侧）×100 ↔ 分（库侧）。</summary>
        public sealed class CentsConverter : ValueConverter<decimal, int>
        {
            public CentsConverter()
                : base(delegate(decimal v) { return (int)(v * 100m); }, delegate(int v) { return v / 100m; })
            {
            }
        }

        [Table("vc_cents")]
        public class CentsRow
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "amount")]
            [ValueConverter(typeof(CentsConverter))]
            public decimal Amount { get; set; }
        }

        private static void Prepare(WaahDBLContext db)
        {
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_cents");
            db.Ado.ExecuteSql("CREATE TABLE vc_cents (id INTEGER PRIMARY KEY, amount INTEGER)");
        }

        private static void Seed(WaahDBLContext db)
        {
            db.InsertInto<CentsRow>().Values(new List<CentsRow>
            {
                new CentsRow { Id = 1, Amount = 1.50m },
                new CentsRow { Id = 2, Amount = 2.00m },
                new CentsRow { Id = 3, Amount = 2.50m },
            }).Execute();
        }

        /// <summary>库里存的确实是「分」（写路径先把 1.5 元换成 150）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 写路径_按库侧形状存()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db);

                object raw = db.Ado.ExecuteScalar("SELECT amount FROM vc_cents WHERE id = 1");
                Assert.Equal(150L, Convert.ToInt64(raw));
            }
        }

        /// <summary>
        /// <b>等值比较必须命中</b>：<c>Where(x =&gt; x.Amount == 1.5m)</c> 的参数要按 150 出库。
        /// 之前若错绑成 1.5，这条会静默返回 0 行。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 等值比较_按库侧形状转换后命中()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db);

                List<CentsRow> hit = db.From<CentsRow>("c").Where(c => c.Amount == 1.5m).ToList();

                Assert.Single(hit);
                Assert.Equal(1, hit[0].Id);
            }
        }

        /// <summary>大小比较同理（<c>&gt; 2.0 元</c>）—— 参数转换是同一个入口。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 大小比较_按库侧形状转换后命中()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db);

                // V46：OrderBy 在 IProjection 上（先 Select 再排序）
                List<CentsRow> hit = db.From<CentsRow>("c")
                    .Where(c => c.Amount > 2.0m)
                    .Select(c => c)
                    .OrderBy<CentsRow>(c => new object[] { c.Id })
                    .ToList();

                Assert.Single(hit);
                Assert.Equal(3, hit[0].Id);
            }
        }

        /// <summary>
        /// <b>算术在构建期就拒绝</b>（连数据库都不碰）：<c>x.Amount * 2</c> 若放过去，
        /// SQL 会算 <c>分 * 2</c>，与「元 * 2」差 100 倍。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 算术_构建期拒绝_不碰数据库()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db);

                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { db.From<CentsRow>("c").Where(c => c.Amount * 2 > 3m).ToList(); });

                Assert.Contains("ValueConverter", ex.Message);
                Assert.Contains("Sql.Raw", ex.Message);
            }
        }
    }
}
