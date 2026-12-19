using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 集合运算「继续追加<b>叶子</b>成员」：<c>ISetQuery&lt;T&gt;</c> 上的 4 个
    /// <c>&lt;TResult&gt;(IProjection&lt;TResult&gt;)</c> 重载 + <c>OrderBy&lt;TResult&gt;</c>。
    /// <para>
    /// <b>为什么需要这条边</b>：<c>IProjection.Union(IProjection)</c> 只能写「叶 op 叶」，
    /// <c>ISetQuery.Union(ISetQuery)</c> 只能写「复合 op 复合」。于是
    /// <c>a.Union(b).UnionAll(c)</c>（三个成员）在公开 API 上<b>根本写不出来</b>——
    /// 而它是最常见的多源合并形态。补上 <c>ISetQuery.Union(IProjection)</c> 后，
    /// 任意长度的左倾链都能表达（SQL 的左结合语义天然对应）。
    /// </para>
    /// <para>
    /// <b>泛型为什么在方法上</b>：用户要求 <c>.Union&lt;OrderRow&gt;(…)</c> 这种显式写法。
    /// C# 没有「类型参数相等约束」，所以方法上的 <c>TResult</c> 与接收者的 <c>T</c> 无关，
    /// 两边列结构一致性由构建期校验兜底（见本文件后三条用例）。
    /// </para>
    /// </summary>
    public class SetOperationAppendTests
    {
        private static readonly IDialect[] AllDialects = new IDialect[]
        {
            new SqlServerDialect(),
            new MySqlDialect(),
            new PostgreSqlDialect(),
            new OracleDialect(),
            new SqliteDialect()
        };

        private static WaahDBLContext Ctx(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        private static IDialect ByName(string name)
        {
            for (int i = 0; i < AllDialects.Length; i++)
            {
                if (AllDialects[i].Name == name)
                {
                    return AllDialects[i];
                }
            }

            throw new ArgumentOutOfRangeException("name", name, "未知方言。");
        }

        /// <summary>投影结果类型（对应 <see cref="DmlOrderProbe"/> 的 Id / Status）。</summary>
        public sealed class SetRow
        {
            public int Id { get; set; }

            public string Label { get; set; }
        }

        /// <summary>只有一列，用于「列数不一致」。</summary>
        public sealed class IdOnlyRow
        {
            public int Id { get; set; }
        }

        /// <summary>列数相同但列名不同，用于「列名不一致」。</summary>
        public sealed class RenamedRow
        {
            public int Id { get; set; }

            public string Title { get; set; }
        }

        /// <summary>列名相同但第二列类型不同，用于「类型不一致」。</summary>
        public sealed class TypedRow
        {
            public int Id { get; set; }

            public int Label { get; set; }
        }

        /// <summary>一条「叶」投影：Id + Label，不带排序分页。</summary>
        private static IProjection<SetRow> Leaf(WaahDBLContext db, string status)
        {
            return db.From<DmlOrderProbe>()
                .Where(x => x.Status == status)
                .Select(x => new SetRow { Id = x.Id, Label = x.Status });
        }

        /// <summary>一条带 ORDER BY 的叶投影（不带分页）。</summary>
        private static IProjection<SetRow> OrderedLeaf(WaahDBLContext db, string status)
        {
            return Leaf(db, status).OrderBy(r => new object[] { r.Id });
        }

        /// <summary>一条 top-N 叶投影（ORDER BY + Take）。</summary>
        private static IProjection<SetRow> TopLeaf(WaahDBLContext db, string status, int take)
        {
            return Leaf(db, status).OrderBy(r => new object[] { r.Id }).Take(take);
        }

        // ═══════════════ ① 四算子串联（四家；Oracle 的 EXCEPT 是 MINUS）═══════════════

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        public void 追加叶子成员_四算子串联四家可用(string name)
        {
            IDialect dialect = ByName(name);

            using (WaahDBLContext db = Ctx(dialect))
            {
                string sql = Leaf(db, "A")
                    .Union(Leaf(db, "B"))
                    .UnionAll(Leaf(db, "C"))
                    .Intersect(Leaf(db, "D"))
                    .Except(Leaf(db, "E"))
                    .ToRendered().Sql;

                Assert.Contains(" UNION ", sql);
                Assert.Contains(" UNION ALL ", sql);
                Assert.Contains(" INTERSECT ", sql);

                // Oracle 的差集关键字是 MINUS，不是 EXCEPT（渲染器负责换名）。
                Assert.Contains(dialect.Name == "Oracle" ? " MINUS " : " EXCEPT ", sql);
            }
        }

        /// <summary>
        /// <b>SQLite 上左倾链也成立</b>：它的「compound 成员必须是 simple SELECT」限制只针对
        /// <b>括号化的成员</b>；左倾链的每个成员都是叶子、且左结合与树形一致 ⇒ 无需括号 ⇒ 合法。
        /// <para>
        /// 这条是<b>反向</b>的：它证明新重载<b>不给 SQLite 制造新的能力分裂</b>
        /// （既有 <c>a.Union(b).UnionAll(c.Union(d))</c> 那种右嵌套仍会抛，见 D133 的括号门禁）。
        /// </para>
        /// </summary>
        [Fact]
        public void 追加叶子成员_SQLite左倾链也合法()
        {
            using (WaahDBLContext db = Ctx(ByName("Sqlite")))
            {
                string sql = Leaf(db, "A")
                    .Union(Leaf(db, "B"))
                    .Intersect(Leaf(db, "C"))
                    .ToRendered().Sql;

                Assert.Contains(" INTERSECT ", sql);
            }
        }

        // ═══════════════ ② 三成员左链（本次要打开的核心能力）═══════════════

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 三成员左链_五方言都能写(string name)
        {
            using (WaahDBLContext db = Ctx(ByName(name)))
            {
                string sql = Leaf(db, "A")
                    .Union(Leaf(db, "B"))
                    .UnionAll(Leaf(db, "C"))
                    .ToRendered().Sql;

                Assert.Contains(" UNION ", sql);
                Assert.Contains(" UNION ALL ", sql);
            }
        }

        // ═══════════════ ③ 匿名类型：方法层泛型不牺牲它的可用性 ═══════════════

        /// <summary>
        /// 匿名类型照常可用——这是「不强制写 <c>&lt;TResult&gt;</c>」的直接收益：
        /// 三个分支都用同一个匿名形状，<c>T</c> 由 <c>Select</c> 推断，之后一路沿用。
        /// </summary>
        [Fact]
        public void 匿名类型也能追加第三个成员()
        {
            using (WaahDBLContext db = Ctx(ByName("PostgreSql")))
            {
                var a = db.From<DmlOrderProbe>().Where(x => x.Status == "A")
                    .Select(x => new { x.Id, x.Status });
                var b = db.From<DmlOrderProbe>().Where(x => x.Status == "B")
                    .Select(x => new { x.Id, x.Status });
                var c = db.From<DmlOrderProbe>().Where(x => x.Status == "C")
                    .Select(x => new { x.Id, x.Status });

                string sql = a.Union(b).UnionAll(c).ToRendered().Sql;

                Assert.Contains(" UNION ", sql);
                Assert.Contains(" UNION ALL ", sql);
            }
        }

        // ═══════════════ ④ OrderBy 泛型 / 非泛型逐字节相同 ═══════════════

        /// <summary>
        /// <c>.OrderBy(r =&gt; …)</c> 与 <c>.OrderBy&lt;SetRow&gt;(r =&gt; …)</c> 必须产出
        /// <b>逐字节相同</b>的 SQL —— 两者只是「结果类型写不写」的区别，不能有第二条渲染分支。
        /// <para>
        /// 顺带钉住重载共存：非泛型那个走 <c>typeof(T)</c>、泛型那个走 <c>typeof(TResult)</c>，
        /// 但绑定别名都是 <c>"sq"</c>。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void OrderBy泛型与非泛型产物逐字节相同(string name)
        {
            IDialect dialect = ByName(name);

            using (WaahDBLContext db = Ctx(dialect))
            {
                string plain = Leaf(db, "A").Union(Leaf(db, "B"))
                    .OrderBy(r => new object[] { r.Id })
                    .ToRendered().Sql;

                string generic = Leaf(db, "A").Union(Leaf(db, "B"))
                    .OrderBy<SetRow>(r => new object[] { r.Id })
                    .ToRendered().Sql;

                Assert.Equal(plain, generic);
            }
        }

        // ═══════════════ ⑤ 成员 top-N：自动包派生表（否则 LIMIT 作用于整体）═══════════════

        /// <summary>
        /// <b>右成员带 top-N 必须包成派生表</b>。
        /// <para>
        /// 不包的话产物是 <c>… UNION SELECT … ORDER BY x LIMIT 10</c>，而 SQL 标准规定
        /// compound 之后的 <c>ORDER BY/LIMIT</c> 作用于<b>整体</b> ⇒ 语义从「该成员取 10 行」
        /// 静默变成「合并后取 10 行」。这是本轮修掉的既有静默 bug。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 右成员带Take_自动包派生表(string name)
        {
            IDialect dialect = ByName(name);

            using (WaahDBLContext db = Ctx(dialect))
            {
                string sql = Leaf(db, "A").Union(TopLeaf(db, "B", 10)).ToRendered().Sql;

                // 派生表别名（各方言引号不同，只断言名字）+ SELECT *
                Assert.Contains("__u", sql);
                Assert.Contains("SELECT * FROM", sql);
            }
        }

        /// <summary>左成员带 top-N 同样要包——第一个 SELECT 的 LIMIT 一样会被标准吃掉。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 左成员带Take_也包派生表(string name)
        {
            IDialect dialect = ByName(name);

            using (WaahDBLContext db = Ctx(dialect))
            {
                string sql = TopLeaf(db, "A", 10).Union(Leaf(db, "B")).ToRendered().Sql;

                Assert.Contains("__u", sql);
                Assert.Contains("SELECT * FROM", sql);
            }
        }

        /// <summary>
        /// <b>只带 ORDER BY、不带 Skip/Take 的成员被否决</b>：SQL 不保证排序穿透集合运算，
        /// 包成派生表也一样 —— 静默接受等于骗人，构建期抛并给两条真出路。
        /// </summary>
        [Fact]
        public void 只带OrderBy不带分页_构建期否决()
        {
            using (WaahDBLContext db = Ctx(ByName("PostgreSql")))
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { Leaf(db, "A").Union(OrderedLeaf(db, "B")); });

                Assert.Equal("集合运算成员排序", error.Feature);
                Assert.Contains("Take", error.Message);
                Assert.Contains("集合运算【之后】", error.Message);
            }
        }

        // ═══════ ⑤-2 复合成员自带排序/分页：必须先落成派生表，否则被静默丢弃 ═══════

        /// <summary>
        /// <b>复合成员（本身就是一条 UNION 链）带 Take，再并第三个成员</b>：<c>Take</c> 必须落盘。
        /// <para>
        /// 缺陷形态：<c>_orderBy</c> / <c>_skip</c> / <c>_take</c> 只挂在 <c>SetOperationBuilder</c>
        /// 的字段上，而只有 <c>WrapSetOperation()</c> 会读它们。此前 <c>Combine</c> 直接取
        /// <c>_setNode</c>，于是 <c>a.Union(b).Take(5).UnionAll(c)</c> 里的 <c>Take(5)</c>
        /// <b>被静默丢弃</b> —— 构建期不报错、运行期多返回行，属「静默错结果」。
        /// </para>
        /// <para>
        /// 判别：修复前产物里<b>没有</b> <c>__u</c>（复合操作数不加派生表），修复后有一层；
        /// 且该方言的分页片段必须真的出现在产物里。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 复合成员带Take_落成派生表不丢分页(string name)
        {
            IDialect dialect = ByName(name);

            using (WaahDBLContext db = Ctx(dialect))
            {
                ISetQuery<SetRow> chain = Leaf(db, "A").Union(Leaf(db, "B"));

                string sql = chain
                    .OrderBy(r => new object[] { r.Id })
                    .Take(5)
                    .UnionAll(Leaf(db, "C"))
                    .ToRendered().Sql;

                // ① 复合操作数被包成派生表（修复前这里是 false：Take 直接消失）
                Assert.Contains("__u", sql);

                // ② 分页片段留在派生的子查询里，而不是被吃掉。
                //    ★ V85 后「只 Take 不 Skip」有两种合法形态：能出前缀 TOP 的方言（SQL Server）
                //    走 TOP (n)，其余走后缀 SelectPagination(n)。断言跟着能力位走，不按方言名分支。
                IPaginationTopDialect top = dialect as IPaginationTopDialect;
                if (top != null)
                {
                    Assert.Contains(top.SelectTopPrefix(5).Trim(), sql);
                    Assert.DoesNotContain("OFFSET", sql);
                }
                else
                {
                    Assert.Contains(dialect.SelectPagination(5).Trim(), sql);
                }
            }
        }

        /// <summary>
        /// <b>复合成员带 Skip + Take</b>：与只带 Take 同一条落盘路径，换成两参分页模板。
        /// </summary>
        [Fact]
        public void 复合成员带SkipTake_落成派生表()
        {
            IDialect dialect = ByName("PostgreSql");

            using (WaahDBLContext db = Ctx(dialect))
            {
                ISetQuery<SetRow> chain = Leaf(db, "A").Union(Leaf(db, "B"));

                string sql = chain
                    .OrderBy(r => new object[] { r.Id })
                    .Skip(2)
                    .Take(5)
                    .UnionAll(Leaf(db, "C"))
                    .ToRendered().Sql;

                Assert.Contains("__u", sql);
                Assert.Contains(dialect.SelectPagination(2, 5).Trim(), sql);
            }
        }

        /// <summary>
        /// <b>复合成员只带 ORDER BY、不带分页</b>：与叶子成员同一规则 —— 构建期否决。
        /// <para>
        /// 若不拦，这条 ORDER BY 会随 <c>Combine</c> 一起被丢弃（排序不穿透集合运算），
        /// 同样是「静默接受一个无效写法」。
        /// </para>
        /// </summary>
        [Fact]
        public void 复合成员只带OrderBy_构建期否决()
        {
            using (WaahDBLContext db = Ctx(ByName("PostgreSql")))
            {
                ISetQuery<SetRow> chain = Leaf(db, "A").Union(Leaf(db, "B"));

                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        chain.OrderBy(r => new object[] { r.Id }).UnionAll(Leaf(db, "C"));
                    });

                Assert.Equal("集合运算成员排序", error.Feature);
                Assert.Contains("Take", error.Message);
            }
        }

        // ═══════════════ ⑥ 列结构三查（方法层泛型的唯一防线）═══════════════

        /// <summary>
        /// <b>列数不一致 ⇒ 构建期抛</b>。编译器放行（<c>TResult</c> 自由），所以这道校验是唯一防线。
        /// </summary>
        [Fact]
        public void 列数不同_构建期抛()
        {
            using (WaahDBLContext db = Ctx(ByName("PostgreSql")))
            {
                ISetQuery<SetRow> chain = Leaf(db, "A").Union(Leaf(db, "B"));
                IProjection<IdOnlyRow> right = db.From<DmlOrderProbe>()
                    .Select(x => new IdOnlyRow { Id = x.Id });

                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { chain.Union<IdOnlyRow>(right); });

                Assert.Equal("集合运算列结构", error.Feature);
                Assert.Contains("列数不一致", error.Message);
            }
        }

        /// <summary>列名不一致 ⇒ 构建期抛（ORDER BY 按列名绑派生表，名字不同会引用不存在的列）。</summary>
        [Fact]
        public void 列名不同_构建期抛()
        {
            using (WaahDBLContext db = Ctx(ByName("PostgreSql")))
            {
                ISetQuery<SetRow> chain = Leaf(db, "A").Union(Leaf(db, "B"));
                IProjection<RenamedRow> right = db.From<DmlOrderProbe>()
                    .Select(x => new RenamedRow { Id = x.Id, Title = x.Status });

                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { chain.Union<RenamedRow>(right); });

                Assert.Equal("集合运算列结构", error.Feature);
                Assert.Contains("列名不一致", error.Message);
                Assert.Contains("Label", error.Message);
                Assert.Contains("Title", error.Message);
            }
        }

        /// <summary>对应列类型不一致 ⇒ 构建期抛（不替用户做隐式转换猜测）。</summary>
        [Fact]
        public void 列类型不同_构建期抛()
        {
            using (WaahDBLContext db = Ctx(ByName("PostgreSql")))
            {
                ISetQuery<SetRow> chain = Leaf(db, "A").Union(Leaf(db, "B"));

                // Label 在 SetRow 是 string、在 TypedRow 是 int ⇒ 第 2 列类型不一致。
                IProjection<TypedRow> right = db.From<DmlOrderProbe>()
                    .Select(x => new TypedRow { Id = x.Id, Label = x.Id });

                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { chain.Union<TypedRow>(right); });

                Assert.Equal("集合运算列结构", error.Feature);
                Assert.Contains("类型不一致", error.Message);
            }
        }

        /// <summary>
        /// <b>列结构一致时即使 C# 类型不同也放行</b>：SQL 本来就允许两个列名/类型相同的查询合并，
        /// 物化到 <c>TResult</c> 也是正确的。这道校验比「要求 C# 类型相等」更精确。
        /// </summary>
        [Fact]
        public void 结构相同但类型不同_放行()
        {
            using (WaahDBLContext db = Ctx(ByName("PostgreSql")))
            {
                ISetQuery<SetRow> chain = Leaf(db, "A").Union(Leaf(db, "B"));

                // SameShapeRow 与 SetRow 的列名、顺序、类型完全一致，只是类型不同。
                IProjection<SameShapeRow> right = db.From<DmlOrderProbe>()
                    .Select(x => new SameShapeRow { Id = x.Id, Label = x.Status });

                string sql = chain.Union<SameShapeRow>(right).ToRendered().Sql;
                Assert.Contains(" UNION ", sql);
            }
        }

        /// <summary>与 <see cref="SetRow"/> 列结构完全一致，只是另一个 C# 类型。</summary>
        public sealed class SameShapeRow
        {
            public int Id { get; set; }

            public string Label { get; set; }
        }
    }
}
