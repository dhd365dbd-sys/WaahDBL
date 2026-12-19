using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Formatting
{
    /// <summary>
    /// 关键字 / 函数 / 数据类型大小写后处理的测试。
    /// <para>
    /// 核心保证：① 三个维度各自独立可控；② 复合关键字（INNER JOIN / ORDER BY）原子化不拆；
    /// ③ 不误伤字符串字面量、引号标识符、参数占位、列名/别名、注释。
    /// </para>
    /// </summary>
    public class KeywordCaseTests
    {
        // ─────────────── 单元级：直接测 KeywordCaseApplier ───────────────

        private static SqlFormatOptions Lower()
        {
            return new SqlFormatOptions { KeywordCase = KeywordCase.Lower };
        }

        private static SqlFormatOptions Upper()
        {
            return new SqlFormatOptions { KeywordCase = KeywordCase.Upper };
        }

        [Fact]
        public void 关键字Lower_基本子句转小写()
        {
            string sql = KeywordCaseApplier.Apply("SELECT * FROM t WHERE a = 1 ORDER BY b", Lower());

            Assert.Equal("select * from t where a = 1 order by b", sql);
        }

        [Fact]
        public void 关键字Upper_基本子句转大写()
        {
            string sql = KeywordCaseApplier.Apply("select * from t where a = 1", Upper());

            Assert.Equal("SELECT * FROM t WHERE a = 1", sql);
        }

        [Fact]
        public void 复合关键字INNER_JOIN_原子化不拆()
        {
            string sql = KeywordCaseApplier.Apply("SELECT * FROM a INNER JOIN b ON a.id = b.id", Lower());

            Assert.Equal("select * from a inner join b on a.id = b.id", sql);
        }

        [Fact]
        public void 复合关键字ORDER_BY_原子化不拆()
        {
            string sql = KeywordCaseApplier.Apply("SELECT x FROM t ORDER BY x DESC", Lower());

            Assert.Equal("select x from t order by x desc", sql);
        }

        [Fact]
        public void 字符串字面量里的关键字不改写()
        {
            string sql = KeywordCaseApplier.Apply("SELECT 'select' AS x, 'FROM' AS y FROM t", Lower());

            // 字面量里的 select/FROM 原样；但 AS/FROM 是关键字，转小写。
            Assert.Equal("select 'select' as x, 'FROM' as y from t", sql);
        }

        [Fact]
        public void 引号标识符里的文本不改写()
        {
            string sql = KeywordCaseApplier.Apply("SELECT \"Order\" FROM \"Group\"", Lower());

            Assert.Equal("select \"Order\" from \"Group\"", sql);
        }

        [Fact]
        public void 反引号标识符里的文本不改写()
        {
            string sql = KeywordCaseApplier.Apply("SELECT `Order` FROM `Group`", Lower());

            Assert.Equal("select `Order` from `Group`", sql);
        }

        [Fact]
        public void 参数占位不改写()
        {
            string sql = KeywordCaseApplier.Apply("SELECT * FROM t WHERE a = @p0 AND b = :p1", Lower());

            Assert.Equal("select * from t where a = @p0 and b = :p1", sql);
        }

        [Fact]
        public void 函数Lower_函数名转小写()
        {
            SqlFormatOptions opt = new SqlFormatOptions { FunctionCase = FunctionCase.Lower };
            string sql = KeywordCaseApplier.Apply("SELECT COUNT(*), COALESCE(a, b) FROM t", opt);

            Assert.Equal("SELECT count(*), coalesce(a, b) FROM t", sql);
        }

        [Fact]
        public void 函数Lower_不误伤关键字()
        {
            SqlFormatOptions opt = new SqlFormatOptions { FunctionCase = FunctionCase.Lower };
            string sql = KeywordCaseApplier.Apply("SELECT COUNT(*) FROM t", opt);

            // FROM 是关键字不是函数，不受 FunctionCase 影响（保持原样大写）。
            Assert.Equal("SELECT count(*) FROM t", sql);
        }

        [Fact]
        public void 数据类型Upper_CAST里的类型转大写()
        {
            SqlFormatOptions opt = new SqlFormatOptions { DataTypeCase = DataTypeCase.Upper };
            string sql = KeywordCaseApplier.Apply("SELECT CAST(a AS varchar(10)) FROM t", opt);

            Assert.Equal("SELECT CAST(a AS VARCHAR(10)) FROM t", sql);
        }

        [Fact]
        public void 数据类型Upper_CONVERT里的类型转大写()
        {
            SqlFormatOptions opt = new SqlFormatOptions { DataTypeCase = DataTypeCase.Upper };
            string sql = KeywordCaseApplier.Apply("SELECT CONVERT(int, a) FROM t", opt);

            Assert.Equal("SELECT CONVERT(INT, a) FROM t", sql);
        }

        [Fact]
        public void 三个维度独立_关键字Lower不影响函数和类型()
        {
            SqlFormatOptions opt = new SqlFormatOptions
            {
                KeywordCase = KeywordCase.Lower,
                FunctionCase = FunctionCase.Preserve,
                DataTypeCase = DataTypeCase.Preserve
            };

            string sql = KeywordCaseApplier.Apply("SELECT COUNT(*) FROM t", opt);

            // 关键字转小写，但 COUNT 是函数（Preserve）保持大写。
            Assert.Equal("select COUNT(*) from t", sql);
        }

        [Fact]
        public void 行注释里的关键字不改写()
        {
            string sql = KeywordCaseApplier.Apply("SELECT * FROM t -- WHERE a = 1\nORDER BY b", Lower());

            Assert.Equal("select * from t -- WHERE a = 1\norder by b", sql);
        }

        [Fact]
        public void 块注释里的关键字不改写()
        {
            string sql = KeywordCaseApplier.Apply("SELECT * /* FROM x */ FROM t", Lower());

            Assert.Equal("select * /* FROM x */ from t", sql);
        }

        [Fact]
        public void 全Preserve_原样返回()
        {
            string sql = "SELECT * FROM t WHERE a = 'select'";
            string result = KeywordCaseApplier.Apply(sql, new SqlFormatOptions());

            Assert.Equal(sql, result);
        }

        // ─────────────── 端到端：经 ToRenderedPretty 验证 ───────────────

        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.Format = new SqlFormatOptions { Enabled = true };
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 端到端_KeywordCase_Lower_经渲染器生效()
        {
            using (WaahDBLContext db = CreateContext())
            {
                db.Options.Format.KeywordCase = KeywordCase.Lower;

                string sql = db.From<PpLotDetail>().Where(x => x.Seq > 5).ToRenderedPretty().Sql;

                Assert.Contains("select", sql);
                Assert.Contains("from", sql);
                Assert.Contains("where", sql);
                Assert.DoesNotContain("SELECT", sql);
            }
        }

        [Fact]
        public void 端到端_复合关键字INNER_JOIN_经渲染器不拆()
        {
            using (WaahDBLContext db = CreateContext())
            {
                db.Options.Format.KeywordCase = KeywordCase.Lower;

                string sql = db.From<DmlOrderProbe, DmlDetailProbe>("o", "d")
                    .InnerJoin<DmlOrderProbe, DmlDetailProbe>((o, d) => o.Id == d.OrderId)
                    .ToRenderedPretty().Sql;

                Assert.Contains("inner join", sql);
                Assert.DoesNotContain("INNER JOIN", sql);
            }
        }
    }
}
