using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.PostgreSql;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>批内重复冲突键测试用实体（复合主键，非自增）。</summary>
    [Table("t_dup_probe", Schema = "dbo")]
    public class DupKeyProbe
    {
        [Column(Name = "lot_no", IsPrimary = true, Length = 50)]
        public string LotNo { get; set; }

        [Column(IsPrimary = true)]
        public int Seq { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }
    }

    /// <summary>
    /// 批内重复冲突键的<b>构建期</b>行为（D137）。
    /// <para>
    /// 这组只碰渲染产物（<c>ToRendered</c>）与参数清单，不碰真库 —— 逻辑本身与方言无关，
    /// 用最小测试方言即可；五家的一致性与落库结果由 <c>RealDb.Tests/08-Upsert/03</c> 证明。
    /// </para>
    /// </summary>
    public class DuplicateKeyBehaviorTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            // 用真实 provider 方言：核心包的 TestDialect 没有 Upsert 渲染（能力位 false）。
            // 这组断言与方言无关（判重/裁剪/报文），任选一家即可。
            options.Dialect = new PostgreSqlDialect();
            return new WaahDBLContext(options);
        }

        private static DupKeyProbe Row(string lotNo, int seq, decimal qty)
        {
            return new DupKeyProbe { LotNo = lotNo, Seq = seq, Qty = qty };
        }

        /// <summary>
        /// <b>默认策略：构建期抛</b>，且异常要能定位到具体是哪两条、哪个键值。
        /// <para>
        /// 只报「有重复」不够 —— 几千行的批里没键值等于让用户自己找。
        /// </para>
        /// </summary>
        [Fact]
        public void 默认_重复键构建期抛_报文含键值与下标()
        {
            using (WaahDBLContext db = CreateContext())
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<DupKeyProbe>()
                        .Values(new DupKeyProbe[] { Row("A", 1, 1m), Row("A", 1, 2m) })
                        .ToRendered();
                });

                Assert.Contains("重复的冲突键", ex.Message);
                Assert.Contains("lot_no=A", ex.Message);
                Assert.Contains("Seq=1", ex.Message);
                Assert.Contains("第 0 条与第 1 条", ex.Message);

                // 三条出路都要写出来（否则用户只知道错、不知道怎么改）。
                Assert.Contains("GroupBy", ex.Message);
                Assert.Contains("KeepLast", ex.Message);
                Assert.Contains("KeepFirst", ex.Message);
            }
        }

        /// <summary>
        /// <b>复合键按「整组相等」判重</b>：<c>lot_no</c> 相同但 <c>Seq</c> 不同 ⇒ 不是重复。
        /// <para>
        /// 这条防的是「只拿第一列当键」这种偷工减料 —— 那会把合法的两条不同记录吞掉一条。
        /// </para>
        /// </summary>
        [Fact]
        public void 复合键_任一列不同即不算重复()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Upsert<DupKeyProbe>()
                    .Values(new DupKeyProbe[] { Row("A", 1, 1m), Row("A", 2, 2m), Row("B", 1, 3m) })
                    .ToRendered().Sql;

                Assert.Contains("VALUES", sql);
            }
        }

        /// <summary>
        /// <b>大小写按 CLR 精确比较</b>：<c>'A'</c> 与 <c>'a'</c> 不算重复。
        /// <para>
        /// 这是刻意的边界（见 <c>DuplicateKeyInspector</c> 注释）：数据库排序规则可能更宽
        /// （SS / MySQL 视其为同一个键）。库内若跟着归一，就会在 PG 上把两个不同的键合并 —— 那才是错值。
        /// 所以只认精确相等，剩下的交给数据库（可能仍报重复键，也可能落两行）。
        /// </para>
        /// </summary>
        [Fact]
        public void 键比较是CLR精确比较_大小写不同不算重复()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Upsert<DupKeyProbe>()
                    .Values(new DupKeyProbe[] { Row("A", 1, 1m), Row("a", 1, 2m) })
                    .ToRendered().Sql;

                Assert.Contains("VALUES", sql);
            }
        }

        /// <summary>
        /// <b>KeepLast 保留最后一条</b>：用参数清单证明落库的是第二行的值（22 而不是 11）。
        /// <para>
        /// <c>BatchSize = 1</c> 只渲染第一块，所以参数清单里就是「去重后剩下的那一条」。
        /// </para>
        /// </summary>
        [Fact]
        public void KeepLast_保留最后一条的值()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IReadOnlyList<ParameterSpec> parameters = db.Upsert<DupKeyProbe>()
                    .Values(new DupKeyProbe[] { Row("A", 1, 11m), Row("A", 1, 22m) })
                    .Config(c =>
                    {
                        c.BatchSize = 1;
                        c.DuplicateKeys = DuplicateKeyBehavior.KeepLast;
                    })
                    .ToRendered().Parameters;

                Assert.Contains(parameters, p => object.Equals(p.Value, 22m));
                Assert.DoesNotContain(parameters, p => object.Equals(p.Value, 11m));
            }
        }

        /// <summary><b>KeepFirst 保留第一条</b>（与 <c>.DoNothing()</c> 的顺序语义一致）。</summary>
        [Fact]
        public void KeepFirst_保留第一条的值()
        {
            using (WaahDBLContext db = CreateContext())
            {
                IReadOnlyList<ParameterSpec> parameters = db.Upsert<DupKeyProbe>()
                    .Values(new DupKeyProbe[] { Row("A", 1, 11m), Row("A", 1, 22m) })
                    .Config(c =>
                    {
                        c.BatchSize = 1;
                        c.DuplicateKeys = DuplicateKeyBehavior.KeepFirst;
                    })
                    .ToRendered().Parameters;

                Assert.Contains(parameters, p => object.Equals(p.Value, 11m));
                Assert.DoesNotContain(parameters, p => object.Equals(p.Value, 22m));
            }
        }

        /// <summary>
        /// <b>三条重复只留一条</b>（不是「两两去重」留下两条）：KeepFirst 留第一、KeepLast 留第三。
        /// <para>
        /// 用「值」区分：1/2/3 三条同键。
        /// </para>
        /// </summary>
        [Fact]
        public void 三条重复_KeepFirst留一_KeepLast留三()
        {
            using (WaahDBLContext db = CreateContext())
            {
                DupKeyProbe[] rows = new DupKeyProbe[] { Row("A", 1, 1m), Row("A", 1, 2m), Row("A", 1, 3m) };

                IReadOnlyList<ParameterSpec> first = db.Upsert<DupKeyProbe>()
                    .Values(rows)
                    .Config(c =>
                    {
                        c.BatchSize = 1;
                        c.DuplicateKeys = DuplicateKeyBehavior.KeepFirst;
                    })
                    .ToRendered().Parameters;

                Assert.Contains(first, p => object.Equals(p.Value, 1m));
                Assert.DoesNotContain(first, p => object.Equals(p.Value, 3m));

                IReadOnlyList<ParameterSpec> last = db.Upsert<DupKeyProbe>()
                    .Values(rows)
                    .Config(c =>
                    {
                        c.BatchSize = 1;
                        c.DuplicateKeys = DuplicateKeyBehavior.KeepLast;
                    })
                    .ToRendered().Parameters;

                Assert.Contains(last, p => object.Equals(p.Value, 3m));
                Assert.DoesNotContain(last, p => object.Equals(p.Value, 1m));
            }
        }

        /// <summary>
        /// <b>单条实体走快路径</b>：不做键解析、不分配字典，也不能因为「没有冲突键」而抛。
        /// <para>
        /// Upsert 最常见的用法就是单条；去重逻辑若有副作用（例如强解主键），会在这里炸。
        /// </para>
        /// </summary>
        [Fact]
        public void 单条实体_不做重复检测()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.Upsert<DupKeyProbe>()
                    .Values(new DupKeyProbe[] { Row("A", 1, 1m) })
                    .ToRendered().Sql;

                Assert.Contains("VALUES", sql);
            }
        }

        /// <summary>
        /// <b>显式 <c>.On()</c> 走显式键</b>：此时判重用的不是主键，而是 <c>.On()</c> 给的列。
        /// <para>
        /// 两行主键不同、但 <c>.On()</c> 指定的列相同 ⇒ 数据库侧会冲突 ⇒ 必须判为重复。
        /// 这条防的是「判重固定用主键、忽略 .On()」——那样冲突键是 A、判重却按 B，等于没拦。
        /// </para>
        /// </summary>
        [Fact]
        public void 显式On_按显式键判重()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Upsert<DupKeyProbe>()
                        .Values(new DupKeyProbe[] { Row("A", 1, 1m), Row("A", 9, 2m) })
                        .On(x => x.LotNo)
                        .ToRendered();
                });
            }
        }
    }
}
