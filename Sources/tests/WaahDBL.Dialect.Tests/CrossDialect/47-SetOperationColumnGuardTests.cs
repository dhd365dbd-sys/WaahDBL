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
    /// 集合运算<b>列结构校验</b>的回归测试（V86）。
    /// <para>
    /// <b>为什么单独成文件</b>：这道守卫此前用的是「结果类型的可写属性集」，而它是<b>类型级</b>的
    /// （<c>TinyProbe</c> 恒有 <c>[Id, LotNo]</c> 两个属性），与实际渲染的<b>投影级</b>列在
    /// 「部分投影」下不等价。于是守卫在两条主路径上各空转一次：
    /// </para>
    /// <list type="number">
    /// <item>左侧投影 1 列、右侧 2 列 ⇒ 两边属性集都是 <c>[Id, LotNo]</c> ⇒ 判「一致」放行
    ///   ⇒ 发出 <c>SELECT a.Id UNION SELECT b.Id, b.lot_no</c>，数据库必报列数不等（晚失败）；</item>
    /// <item>两边各 1 列但一个是 <c>Id</c>、一个是 <c>lot_no</c> ⇒ 属性集仍相同 ⇒ 放行
    ///   ⇒ 物化按属性序 <c>SetValue</c>，<c>lot_no</c> 的值被写进 <c>Id</c>（<b>静默错值</b>）。</item>
    /// </list>
    /// <para>
    /// 另有一条独立缺陷：匿名类型的可写属性恒为 0，而旧实现把「两边都是 0 列」当作
    /// 「标量投影」直接放行 —— 于是匿名类型的列结构校验<b>整条空转</b>。
    /// </para>
    /// <para>
    /// <b>为什么断言「抛」而不是断言 SQL</b>：这些写法本来就不该产出 SQL。能产出 SQL
    /// 恰恰说明守卫没生效，所以「抛」才是这个契约本身。
    /// </para>
    /// </summary>
    public class SetOperationColumnGuardTests
    {
        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            switch (dialectName)
            {
                case "SqlServer": options.Dialect = new SqlServerDialect(); break;
                case "PostgreSql": options.Dialect = new PostgreSqlDialect(); break;
                case "MySql": options.Dialect = new MySqlDialect(); break;
                case "Oracle": options.Dialect = new OracleDialect(); break;
                case "Sqlite": options.Dialect = new SqliteDialect(); break;
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 匿名类型：右侧多一列。
        /// <para>
        /// ⚠️ 入口必须是 <c>ISetQuery&lt;T&gt;.Union&lt;TResult&gt;</c>（自由泛型）——
        /// <c>IProjection&lt;T&gt;.Union</c> 的 <c>TResult</c> 属接口参数，异形投影编译期就 CS1503，
        /// 根本碰不到运行期。所以先合成一条同形的 compound，再用自由泛型追加异形成员。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 匿名投影_列数不一致_构建期抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });
                var wide = db.From<TinyProbe>("c").Select(x => new { x.Id, x.LotNo });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    a.Union(b).Union(wide);
                });

                Assert.Equal("集合运算列结构", ex.Feature);
                Assert.Contains("列数不一致", ex.Message);
                Assert.Contains("左边 1 列", ex.Message);
                Assert.Contains("右边 2 列", ex.Message);
            }
        }

        /// <summary>匿名类型：列数相同但投影的列不同（Id vs LotNo）—— 静默错值的那条路。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 匿名投影_列义不一致_构建期抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id });
                var other = db.From<TinyProbe>("c").Select(x => new { x.LotNo });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    a.Union(b).Union(other);
                });

                Assert.Equal("集合运算列结构", ex.Feature);
                Assert.Contains("列名不一致", ex.Message);
            }
        }

        /// <summary>
        /// 具名类型 + 对象初始化器：左侧只投影 Id、右侧投影 Id+LotNo。
        /// <para>
        /// 这是<b>类型级属性集最误导人</b>的形态：两边都是 <c>TinyProbe</c>，属性集完全一样，
        /// 但渲染列数是 1 和 2。旧实现据此判「一致」并产出必然被数据库拒绝的 SQL。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 具名投影_部分投影列数不一致_构建期抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select<TinyProbe, TinyProbe>(x => new TinyProbe { Id = x.Id });
                var b = db.From<TinyProbe>("b").Select<TinyProbe, TinyProbe>(x => new TinyProbe { Id = x.Id });
                var wide = db.From<TinyProbe>("c")
                    .Select<TinyProbe, TinyProbe>(x => new TinyProbe { Id = x.Id, LotNo = x.LotNo });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    a.Union(b).Union(wide);
                });

                Assert.Equal("集合运算列结构", ex.Feature);
                Assert.Contains("列数不一致", ex.Message);
            }
        }

        /// <summary>具名类型：两边各 1 列，但投影的属性不同 —— 物化会把值写进错误属性。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 具名投影_同列数异列义_构建期抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select<TinyProbe, TinyProbe>(x => new TinyProbe { Id = x.Id });
                var b = db.From<TinyProbe>("b").Select<TinyProbe, TinyProbe>(x => new TinyProbe { LotNo = x.LotNo });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    a.Union(b);
                });

                Assert.Equal("集合运算列结构", ex.Feature);
                Assert.Contains("列名不一致", ex.Message);
            }
        }

        /// <summary>
        /// 列数与列名都相同、<b>CLR 类型不同</b> —— 必须抛。
        /// <para>
        /// 这种写法 SQL 往往「能跑」（数据库会做隐式转换），但转换是<b>猜测</b>：
        /// <c>varchar</c> 转 <c>int</c> 会在脏数据上炸、转 <c>decimal</c> 可能静默截断。
        /// 本库的立场是「隐式转换应由用户显式完成」。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 同列名异类型_构建期抛(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                // 别名都叫 Id，但一个是 int、一个是 string。
                // 仍须走自由泛型入口（IProjection<T>.Union 类型固定，异形投影编译期 CS1503）。
                var a = db.From<TinyProbe>("a").Select(x => new { Id = x.Id });
                var mid = db.From<TinyProbe>("m").Select(x => new { Id = x.Id });
                var b = db.From<TinyProbe>("b").Select(x => new { Id = x.LotNo });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    a.Union(mid).Union(b);
                });

                Assert.Equal("集合运算列结构", ex.Feature);
                Assert.Contains("类型不一致", ex.Message);
            }
        }

        /// <summary>对照：两侧完全同形 ⇒ 正常产出 SQL（守卫不能把合法写法也拦掉）。</summary>
        [Theory]
        [InlineData("SqlServer", " UNION ")]
        [InlineData("PostgreSql", " UNION ")]
        [InlineData("MySql", " UNION ")]
        [InlineData("Oracle", " UNION ")]
        [InlineData("Sqlite", " UNION ")]
        public void 同形投影_正常放行(string dialectName, string expectedKeyword)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select(x => new { x.Id, x.LotNo });
                var b = db.From<TinyProbe>("b").Select(x => new { x.Id, x.LotNo });

                string sql = a.Union(b).ToRendered().Sql;

                Assert.Contains(expectedKeyword, sql);
                Assert.Contains("lot_no", sql);
            }
        }

        /// <summary>对照：单列标量投影的集合运算（列数都是 1，应当放行）。</summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 标量投影_正常放行(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                var a = db.From<TinyProbe>("a").Select<TinyProbe, int>(x => x.Id);
                var b = db.From<TinyProbe>("b").Select<TinyProbe, int>(x => x.Id);

                string sql = a.Union(b).ToRendered().Sql;

                Assert.Contains(" UNION ", sql);
            }
        }
    }
}
