using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ValueConversion
{
    /// <summary>
    /// <b>布尔列出现在谓词位时，常量必须按该列的转换器转</b>（D289 缺陷 ①）。
    /// <para>
    /// <b>缺陷形态</b>：<c>Where(x =&gt; x.Flag)</c> 被翻译成 <c>[flag] = @p0</c>，
    /// 而 <c>@p0</c> 是通过 <c>_parameters.Add(expected, <b>null</b>)</c> 建的 ——
    /// <b>没传列</b>，于是 <c>[ValueConverter]</c> 不生效：绑的是 <c>false</c>，
    /// 而库里存的是 <c>'N'</c>。查询<b>不报错、只是查不到</b>，最难查的一类。
    /// </para>
    /// <para>
    /// 四条路径都要覆盖：裸谓词、取反、<c>== true</c>、<c>!= true</c>（后者还带 <c>bool?</c> 的
    /// <c>OR col IS NULL</c> 语义），因为它们分别走 <c>BooleanPredicate</c> 的不同分支。
    /// </para>
    /// </summary>
    [Collection(VcCollection.Name)]
    public class VcBooleanPredicateTests
    {
        /// <summary>bool ↔ <c>"Y"</c> / <c>"N"</c>。</summary>
        public sealed class YesNoConverter : ValueConverter<bool, string>
        {
            public YesNoConverter()
                : base(v => v ? "Y" : "N", v => v == "Y")
            {
            }
        }

        [Table("vc_flag")]
        public class FlagProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            /// <summary>非空布尔列：<c>Where(x =&gt; x.Flag)</c> 这类裸谓词走它。</summary>
            [Column(Name = "flag")]
            [ValueConverter(typeof(YesNoConverter))]
            public bool Flag { get; set; }

            /// <summary>可空布尔列：<c>!= true</c> 时要补 <c>OR col IS NULL</c>。</summary>
            [Column(Name = "opt_flag")]
            [ValueConverter(typeof(YesNoConverter))]
            public bool? OptFlag { get; set; }
        }

        private static void Prepare(WaahDBLContext db)
        {
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_flag");
            db.Ado.ExecuteSql(
                "CREATE TABLE vc_flag (id INTEGER PRIMARY KEY, flag TEXT, opt_flag TEXT)");
        }

        /// <summary>建 3 行：Y/Y、N/N、N/NULL。</summary>
        private static void Seed(WaahDBLContext db)
        {
            db.InsertInto<FlagProbe>().Values(new List<FlagProbe>
            {
                new FlagProbe { Id = 1, Flag = true, OptFlag = true },
                new FlagProbe { Id = 2, Flag = false, OptFlag = false },
                new FlagProbe { Id = 3, Flag = false, OptFlag = null },
            }).Execute();
        }

        /// <summary>库里存的确实是 <c>Y</c>/<c>N</c>（写路径生效的前提）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 写路径_布尔存成YN()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db);

                Assert.Equal("Y", db.Ado.ExecuteScalar("SELECT flag FROM vc_flag WHERE id = 1"));
                Assert.Equal("N", db.Ado.ExecuteScalar("SELECT flag FROM vc_flag WHERE id = 2"));

                // NULL 不进转换器
                Assert.Null(db.Ado.ExecuteScalar("SELECT opt_flag FROM vc_flag WHERE id = 3"));
            }
        }

        /// <summary><b>裸谓词</b> <c>Where(x =&gt; x.Flag)</c>：常量必须绑成 <c>"Y"</c>。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 裸谓词_只命中真实行()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db);

                List<FlagProbe> rows = db.From<FlagProbe>("f").Where(f => f.Flag).ToList();

                Assert.Single(rows);
                Assert.Equal(1, rows[0].Id);

                // 对照组：不加条件时 3 行都在（证明不是表里没数据）
                Assert.Equal(3L, db.From<FlagProbe>("f").Count());
            }
        }

        /// <summary><b>取反</b> <c>Where(x =&gt; !x.Flag)</c>：期望值翻转后仍是 <c>"Y"</c>/<c>"N"</c> 之一。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 取反谓词_只命中假行()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db);

                List<FlagProbe> rows = db.From<FlagProbe>("f").Where(f => !f.Flag).ToList();

                Assert.Equal(2, rows.Count);
                Assert.All(rows, r => Assert.False(r.Flag));
            }
        }

        /// <summary>
        /// <b>显式比较</b> <c>== true</c> / <c>!= true</c>：走 <c>BooleanPredicate</c> 的另一条分支
        /// （<c>TryFoldBooleanComparison</c> 识别「列 vs 常量」后折叠）。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 显式比较_按转换后的值过滤()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db);

                List<FlagProbe> eqTrue = db.From<FlagProbe>("f").Where(f => f.Flag == true).ToList();
                Assert.Single(eqTrue);
                Assert.Equal(1, eqTrue[0].Id);

                List<FlagProbe> neqTrue = db.From<FlagProbe>("f").Where(f => f.Flag != true).ToList();
                Assert.Equal(2, neqTrue.Count);
            }
        }

        /// <summary>
        /// <b>可空布尔 + <c>!= true</c></b>：语义上 <c>null != true</c> 为真，
        /// 故 SQL 要补 <c>OR col IS NULL</c> —— 三行都应命中（库 1 行 Y、1 行 N、1 行 NULL）。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 可空布尔_不等于true_包含NULL行()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);
                Seed(db);

                List<FlagProbe> rows = db.From<FlagProbe>("f").Where(f => f.OptFlag != true).ToList();

                Assert.Equal(2, rows.Count);   // N 行 + NULL 行
                Assert.Contains(rows, r => r.Id == 2);
                Assert.Contains(rows, r => r.Id == 3);
            }
        }
    }
}
