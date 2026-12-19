using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ValueConversion
{
    // ─────────────────────────── 测试实体与转换器 ───────────────────────────

    public enum VcStatus
    {
        Draft = 0,
        Active = 1,
        Closed = 2,
    }

    /// <summary>枚举 ↔ 单字符（E1）。</summary>
    public sealed class VcStatusConverter : ValueConverter<VcStatus, string>
    {
        public VcStatusConverter()
            : base(
                s => s == VcStatus.Draft ? "D" : (s == VcStatus.Active ? "A" : "C"),
                s => s == "D" ? VcStatus.Draft : (s == "A" ? VcStatus.Active : VcStatus.Closed))
        {
        }
    }

    /// <summary>明文 ↔ 加密（反转字符串模拟，E6）。</summary>
    public sealed class VcReverseConverter : ValueConverter<string, string>
    {
        public VcReverseConverter()
            : base(
                v => new string(v.Reverse().ToArray()),
                v => new string(v.Reverse().ToArray()))
        {
        }
    }

    /// <summary>分 ↔ 元（int ↔ decimal，E8）。</summary>
    public sealed class VcCentsConverter : ValueConverter<decimal, int>
    {
        public VcCentsConverter()
            : base(v => (int)Math.Round(v * 100m), v => v / 100m)
        {
        }
    }

    [Table("vc_probe")]
    public class VcProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "status")]
        [ValueConverter(typeof(VcStatusConverter))]
        public VcStatus Status { get; set; }

        /// <summary>可空枚举：验证 null 不进转换器。</summary>
        [Column(Name = "opt_status")]
        [ValueConverter(typeof(VcStatusConverter))]
        public VcStatus? OptionalStatus { get; set; }

        [Column(Name = "secret")]
        [ValueConverter(typeof(VcReverseConverter))]
        public string Secret { get; set; }

        /// <summary>库里存"分"，程序里是"元"。</summary>
        [Column(Name = "amount")]
        [ValueConverter(typeof(VcCentsConverter))]
        public decimal Amount { get; set; }

        /// <summary>无转换器（对照组，A4）。</summary>
        [Column(Name = "name")]
        public string Name { get; set; }
    }

    /// <summary>同一个类里多个转换器互不干扰（A5）。</summary>
    [Table("vc_multi")]
    public class VcMultiProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "s1")]
        [ValueConverter(typeof(VcStatusConverter))]
        public VcStatus S1 { get; set; }

        [Column(Name = "s2")]
        [ValueConverter(typeof(VcReverseConverter))]
        public string S2 { get; set; }
    }

    // ─────────────────────────── 公共基类 ───────────────────────────

    /// <summary>
    /// 值转换组的<b>串行边界</b>（D289）：组内三个测试类共用 <c>vc_probe</c> / <c>vc_multi</c>
    /// （每条都 DROP + CREATE），所以它们之间必须串行。
    /// <para>
    /// <b>但不设 <c>DisableParallelization</c></b>（P37）：那个开关是"整个 collection 独占运行"，
    /// 会让这组与其余 3,000 多条完全串行 —— 全量时间白涨。
    /// 这里只需要"同一 collection 内不并行"（xUnit 的默认语义），
    /// 组外的测试用的是<b>别的表</b>（<c>comb_</c> / <c>smoke_</c> / <c>rw_</c> …），不会撞。
    /// </para>
    /// </summary>
    [CollectionDefinition(VcCollection.Name)]
    public sealed class VcCollection
    {
        public const string Name = "ValueConversionSerial";
    }

    [Collection(VcCollection.Name)]
    public abstract class VcTestBase
    {
        protected static void Prepare(WaahDBLContext db)
        {
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_probe");
            db.Ado.ExecuteSql(
                "CREATE TABLE vc_probe ("
                + "id INTEGER PRIMARY KEY, status TEXT, opt_status TEXT, "
                + "secret TEXT, amount INTEGER, name TEXT)");
        }

        protected static void PrepareMulti(WaahDBLContext db)
        {
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_multi");
            db.Ado.ExecuteSql("CREATE TABLE vc_multi (id INTEGER PRIMARY KEY, s1 TEXT, s2 TEXT)");
        }
    }

    // ─────────────────────────── A. 声明方式 ───────────────────────────

    public class A_DeclarationTests : VcTestBase
    {
        /// <summary>A1 + A4：属性级声明生效；无转换器的列不受影响。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void A1_A4_属性级声明与非转换列共存()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.InsertInto<VcProbe>().Values(new VcProbe
                {
                    Id = 1,
                    Status = VcStatus.Active,
                    Secret = "abc",
                    Amount = 12.34m,
                    Name = "plain",
                }).Execute();

                // 库里：status='A'、secret='cba'、amount=1234、name 原样
                Assert.Equal("A", Convert.ToString(db.Ado.ExecuteScalar("SELECT status FROM vc_probe")));
                Assert.Equal("cba", Convert.ToString(db.Ado.ExecuteScalar("SELECT secret FROM vc_probe")));
                Assert.Equal(1234, Convert.ToInt32(db.Ado.ExecuteScalar("SELECT amount FROM vc_probe")));
                Assert.Equal("plain", Convert.ToString(db.Ado.ExecuteScalar("SELECT name FROM vc_probe")));

                // 读回来：全部还原
                VcProbe loaded = db.From<VcProbe>("v").Where(v => v.Id == 1).First();
                Assert.Equal(VcStatus.Active, loaded.Status);
                Assert.Equal("abc", loaded.Secret);
                Assert.Equal(12.34m, loaded.Amount);
                Assert.Equal("plain", loaded.Name);
            }
        }

        /// <summary>A2：内置转换器（EnumToStringConverter）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void A2_内置EnumToStringConverter()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_builtin");
                db.Ado.ExecuteSql("CREATE TABLE vc_builtin (id INTEGER PRIMARY KEY, s TEXT)");

                db.InsertInto<BuiltinProbe>().Values(new BuiltinProbe
                {
                    Id = 1,
                    Status = VcStatus.Closed,
                }).Execute();

                Assert.Equal("Closed", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT s FROM vc_builtin")));

                BuiltinProbe loaded = db.From<BuiltinProbe>("b").Where(b => b.Id == 1).First();
                Assert.Equal(VcStatus.Closed, loaded.Status);
            }
        }

        /// <summary>A5：一个类里多个转换器互不干扰。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void A5_多个转换器互不干扰()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                PrepareMulti(db);

                db.InsertInto<VcMultiProbe>().Values(new VcMultiProbe
                {
                    Id = 1,
                    S1 = VcStatus.Draft,
                    S2 = "hello",
                }).Execute();

                Assert.Equal("D", Convert.ToString(db.Ado.ExecuteScalar("SELECT s1 FROM vc_multi")));
                Assert.Equal("olleh", Convert.ToString(db.Ado.ExecuteScalar("SELECT s2 FROM vc_multi")));

                VcMultiProbe loaded = db.From<VcMultiProbe>("m").Where(m => m.Id == 1).First();
                Assert.Equal(VcStatus.Draft, loaded.S1);
                Assert.Equal("hello", loaded.S2);
            }
        }

        /// <summary>A6a：特性只接受 IValueConverter 实现。</summary>
        [Fact]
        public void A6_特性只接受IValueConverter()
        {
            Assert.Throws<ArgumentException>(delegate
            {
                new ValueConverterAttribute(typeof(string));
            });
        }

        /// <summary>A6b：转换器缺无参构造 → 首次使用时明确报错。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void A6_转换器缺无参构造_明确报错()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                // 访问该类型会触发映射（进而实例化转换器）
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.From<NoCtorProbe>("n").ToList(); });

                Assert.Contains("无参构造函数", ex.Message);
            }
        }
    }

    [Table("vc_builtin")]
    public class BuiltinProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "s")]
        [ValueConverter(typeof(EnumToStringConverter<VcStatus>))]
        public VcStatus Status { get; set; }
    }

    /// <summary>构造需要参数的转换器（用于验证 A6b）。</summary>
    public sealed class NeedsArgConverter : ValueConverter<VcStatus, string>
    {
        public NeedsArgConverter(string prefix)
            : base(s => prefix + s, s => VcStatus.Draft)
        {
        }
    }

    [Table("vc_noctor")]
    public class NoCtorProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "s")]
        [ValueConverter(typeof(NeedsArgConverter))]
        public VcStatus Status { get; set; }
    }

    // ─────────────────────────── B. 读路径 ───────────────────────────

    public class B_ReadTests : VcTestBase
    {
        private static void Seed(WaahDBLContext db, int count)
        {
            for (int i = 1; i <= count; i++)
            {
                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) "
                    + "VALUES (" + i + ", 'A', NULL, 'k" + i + "', 100, 'n" + i + "')");
            }
        }

        /// <summary>B1：ToList。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void B1_ToList()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db, 3);

                List<VcProbe> rows = db.From<VcProbe>("v").ToList();

                Assert.Equal(3, rows.Count);
                Assert.All(rows, r => Assert.Equal(VcStatus.Active, r.Status));
                Assert.All(rows, r => Assert.Equal(1.00m, r.Amount));
            }
        }

        /// <summary>B2：First / Single。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void B2_First与Single()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db, 1);

                Assert.Equal(VcStatus.Active, db.From<VcProbe>("v").First().Status);
                Assert.Equal(VcStatus.Active, db.From<VcProbe>("v").Single().Status);
            }
        }

        /// <summary>B4：Stream 逐行。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void B4_Stream()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db, 3);

                int count = 0;
                foreach (VcProbe row in db.From<VcProbe>("v").Stream())
                {
                    Assert.Equal(VcStatus.Active, row.Status);
                    count++;
                }

                Assert.Equal(3, count);
            }
        }

        /// <summary>B5：投影到 DTO（有属性 → 能拿到特性）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void B5_投影到DTO()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db, 1);

                VcDto dto = db.From<VcProbe>("v")
                    .Select(v => new VcDto { Id = v.Id, Status = v.Status })
                    .First();

                Assert.Equal(1, dto.Id);
                Assert.Equal(VcStatus.Active, dto.Status);
            }
        }

        /// <summary>B6：投影到匿名类型（预期不支持 —— 匿名类型没有可标注属性）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void B6_投影到匿名类型_行为待定()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db, 1);

                // 记录实际行为：抛 or 不转换？
                Exception caught = null;

                try
                {
                    var row = db.From<VcProbe>("v")
                        .Select(v => new { v.Id, v.Status })
                        .First();

                    Assert.Equal(1, row.Id);
                }
                catch (Exception ex)
                {
                    caught = ex;
                }

                // 这里**不断言支持**，只把实际行为固定下来：
                // 抛了 = 明确不支持（与 EF 一致）；没抛 = 支持。
                // 目前实现抛 ArgumentException（Coerce 拿到 'A' 去转枚举）。
                Assert.NotNull(caught);
                Assert.IsType<ArgumentException>(caught);
            }
        }

        /// <summary>B7：ToScalar 取单列。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void B7_ToScalar()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db, 1);

                // 记录实际行为
                Exception caught = null;

                try
                {
                    VcStatus s = db.From<VcProbe>("v").ToScalar(v => v.Status);
                    Assert.Equal(VcStatus.Active, s);
                }
                catch (Exception ex)
                {
                    caught = ex;
                }

                // 目前实现**不转换**（ToScalar 走 CoerceScalar，拿 'A' 转枚举会抛）
                Assert.NotNull(caught);
            }
        }

        /// <summary>B9：DBNull → 可空属性 = null，且转换器不被调用。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void B9_DBNull到可空属性()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db, 1);   // opt_status 是 NULL

                VcProbe row = db.From<VcProbe>("v").First();

                Assert.Null(row.OptionalStatus);
            }
        }

        /// <summary>B11：空串进入转换器（不算 null）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void B11_空串进入转换器()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) "
                    + "VALUES (1, 'A', NULL, '', 0, 'x')");

                VcProbe row = db.From<VcProbe>("v").First();

                // 反转空串仍是空串 —— 关键是被调用了（不是 null 短路）
                Assert.Equal(string.Empty, row.Secret);
            }
        }
    }

    public class VcDto
    {
        public int Id { get; set; }

        [ValueConverter(typeof(VcStatusConverter))]
        public VcStatus Status { get; set; }
    }
}
