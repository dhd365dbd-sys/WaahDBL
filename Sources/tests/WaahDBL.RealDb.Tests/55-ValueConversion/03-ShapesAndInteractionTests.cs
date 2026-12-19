using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ValueConversion
{
    // ─────────────────────────── E. 值形态 ───────────────────────────

    /// <summary>列表 ↔ CSV（E4）+ 类型白名单放行（H1）。</summary>
    public sealed class VcCsvConverter : ValueConverter<List<int>, string>
    {
        public VcCsvConverter()
            : base(
                list => string.Join(",", list.Select(x => x.ToString())),
                text => text.Length == 0
                    ? new List<int>()
                    : text.Split(',').Select(int.Parse).ToList())
        {
        }
    }

    /// <summary>任意类 ↔ 字符串（H3：自定义类也能放行）。</summary>
    public sealed class VcPairConverter : ValueConverter<VcPair, string>
    {
        public VcPairConverter()
            : base(
                p => p.Left + ":" + p.Right,
                s =>
                {
                    string[] parts = s.Split(':');
                    return new VcPair { Left = parts[0], Right = parts[1] };
                })
        {
        }
    }

    public sealed class VcPair
    {
        public string Left { get; set; }

        public string Right { get; set; }
    }

    [Table("vc_shapes")]
    public class VcShapeProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>E2：枚举 ↔ 整数（存 "1" 的字符串列）。</summary>
        [Column(Name = "as_number")]
        [ValueConverter(typeof(EnumToNumberConverter<VcStatus>))]
        public VcStatus AsNumber { get; set; }

        /// <summary>E3：bool ↔ "Y"/"N"。</summary>
        [Column(Name = "flag")]
        [ValueConverter(typeof(BoolToYNStringConverter))]
        public bool Flag { get; set; }

        /// <summary>E4 + H1：List&lt;int&gt; ↔ CSV（类型不在白名单，靠转换器放行）。</summary>
        [Column(Name = "tags")]
        [ValueConverter(typeof(VcCsvConverter))]
        public List<int> Tags { get; set; }

        /// <summary>H3：自定义类 ↔ 字符串。</summary>
        [Column(Name = "pair")]
        [ValueConverter(typeof(VcPairConverter))]
        public VcPair Pair { get; set; }
    }

    /// <summary>H2：List 没有转换器 → 构建期拒绝。</summary>
    [Table("vc_bad")]
    public class VcBadProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "tags")]
        public List<int> Tags { get; set; }
    }

    public class E_ShapeTests : VcTestBase
    {
        private static void PrepareShapes(WaahDBLContext db)
        {
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_shapes");
            db.Ado.ExecuteSql(
                "CREATE TABLE vc_shapes (id INTEGER PRIMARY KEY, as_number TEXT, flag TEXT, tags TEXT, pair TEXT)");
        }

        /// <summary>E2 + E3：枚举↔数字、bool↔Y/N 的写入形状。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void E2_E3_枚举数字与布尔字母()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                PrepareShapes(db);

                db.InsertInto<VcShapeProbe>().Values(new VcShapeProbe
                {
                    Id = 1,
                    AsNumber = VcStatus.Closed,
                    Flag = true,
                    Tags = new List<int> { 1, 2 },
                    Pair = new VcPair { Left = "a", Right = "b" },
                }).Execute();

                // 枚举按数字 "2" 存；bool 按 "Y" 存
                Assert.Equal("2", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT as_number FROM vc_shapes")));
                Assert.Equal("Y", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT flag FROM vc_shapes")));
            }
        }

        /// <summary>E4 + H1 + H3：List / 自定义类往返。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void E4_H1_H3_列表与自定义类往返()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                PrepareShapes(db);

                db.InsertInto<VcShapeProbe>().Values(new VcShapeProbe
                {
                    Id = 1,
                    AsNumber = VcStatus.Active,
                    Flag = false,
                    Tags = new List<int> { 7, 8, 9 },
                    Pair = new VcPair { Left = "x", Right = "y" },
                }).Execute();

                Assert.Equal("7,8,9", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT tags FROM vc_shapes")));
                Assert.Equal("x:y", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT pair FROM vc_shapes")));

                VcShapeProbe loaded = db.From<VcShapeProbe>("s").Where(s => s.Id == 1).First();

                Assert.Equal(new[] { 7, 8, 9 }, loaded.Tags.ToArray());
                Assert.Equal("x", loaded.Pair.Left);
                Assert.Equal("y", loaded.Pair.Right);
                Assert.False(loaded.Flag);
            }
        }

        /// <summary>H2：List 没有转换器 → 映射期明确拒绝（不是运行期炸）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void H2_列表无转换器_构建期拒绝()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { db.From<VcBadProbe>("b").ToList(); });

                Assert.Contains("不在类型白名单内", ex.Message);
                Assert.Contains("ValueConverter", ex.Message);   // 报错里给了出路
            }
        }
    }

    // ─────────────────────────── G. 与既有机制交互 ───────────────────────────

    public class G_InteractionTests : VcTestBase
    {
        /// <summary>G1：临时表 + 转换器（读 + 写）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void G1_临时表读写都转换()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                using (TempTable<VcProbe> hot = db.TempTable<VcProbe>("vc_hot").Create())
                {
                    db.InsertInto<VcProbe>(hot).Values(new VcProbe
                    {
                        Id = 1,
                        Status = VcStatus.Closed,
                        Secret = "tmp",
                        Amount = 2.50m,
                        Name = "t",
                    }).Execute();

                    VcProbe loaded = db.From<VcProbe>(hot).Where(v => v.Id == 1).First();

                    Assert.Equal(VcStatus.Closed, loaded.Status);
                    Assert.Equal("tmp", loaded.Secret);
                    Assert.Equal(2.50m, loaded.Amount);
                }
            }
        }

        /// <summary>G2：事务内 + 转换器。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void G2_事务内读写都转换()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.InsertInto<VcProbe>().Values(new VcProbe
                    {
                        Id = 1,
                        Status = VcStatus.Draft,
                        Secret = "tx",
                        Amount = 0.01m,
                        Name = "t",
                    }).Execute();

                    VcProbe loaded = db.From<VcProbe>("v").Where(v => v.Id == 1).First();

                    Assert.Equal(VcStatus.Draft, loaded.Status);
                    Assert.Equal(0.01m, loaded.Amount);

                    tx.Commit();
                }

                // 提交后仍能正确读
                Assert.Equal(VcStatus.Draft,
                    db.From<VcProbe>("v").Where(v => v.Id == 1).First().Status);
            }
        }

        /// <summary>G3：AOP 看到的是"转换后的值"（绑给驱动的那个）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void G3_AOP看到转换后的参数值()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                List<object> boundValues = new List<object>();

                db.Aop.Executing += delegate (object s, AopExecutingEventArgs e)
                {
                    if (e.Parameters == null)
                    {
                        return;
                    }

                    for (int i = 0; i < e.Parameters.Count; i++)
                    {
                        boundValues.Add(e.Parameters[i].Value);
                    }
                };

                db.InsertInto<VcProbe>().Values(new VcProbe
                {
                    Id = 1,
                    Status = VcStatus.Active,
                    Secret = "ab",
                    Amount = 1.00m,
                    Name = "a",
                }).Execute();

                // 转换后的形状要出现在 AOP 里：'A'、'ba'、100
                Assert.Contains("A", boundValues);
                Assert.Contains("ba", boundValues);
                Assert.Contains(100, boundValues);
            }
        }
    }
}
