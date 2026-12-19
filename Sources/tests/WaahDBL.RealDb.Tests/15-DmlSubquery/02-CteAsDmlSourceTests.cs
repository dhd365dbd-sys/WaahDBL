using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.DmlSubquery
{
    /// <summary>
    /// <b>CTE 作 DML 源的真库验证</b>（子查询里引用 CTE）。
    /// <para>
    /// <b>此前不可表达</b>：<c>db.From&lt;T&gt;(ctes["c","a"])</c> 进子查询会被
    /// <c>BuildSubquery</c> 构建期拒绝（Feature = <c>子查询表位</c>），
    /// 理由是「表位可能携带 CTE 定义区，而子查询无法把定义提升到外层语句的 WITH」。
    /// 现在补上了这条通道：翻译期收集定义 → 由 DML 节点并入<b>语句级 WITH</b>。
    /// </para>
    /// <para>
    /// <b>为什么是「统一上提」而不是「挂子查询自己的 With」</b>：
    /// 实测五库对子查询内 WITH 的支持度 ——
    /// SQL Server 直接 <c>Incorrect syntax near the keyword 'WITH'</c>；
    /// PG / MySQL / SQLite / Oracle 支持。既然有一家不行，就统一上提到语句级：
    /// 语义等价（CTE 作用域变大但名字不冲突），且五家渲染形态一致、不随方言漂移。
    /// </para>
    /// <para>
    /// <b>Oracle 是个特例</b>：它没有语句首 WITH，上提到 <c>UpdateNode.With</c> 后由渲染器的
    /// 「位置下沉」机制再塞回 SET / WHERE 的子查询里（<c>WITH … UPDATE</c> 在 Oracle 非法）。
    /// 这条路径自动复用了既有下沉逻辑，本组用例顺带守住它。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CteAsDmlSourceTests
    {
        private static void WithOrders(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>UPDATE 的 WHERE 子查询引用 CTE</b>（五库）：
        /// 把「有高价明细的订单」标 VIP。
        /// <para>
        /// CTE <c>big</c> = 明细单价 &gt; 60 的订单号（种子中只有 Durian 80 属订单 4）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void UPDATE_WHERE子查询引用CTE_五库真跑(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                CteSet<CteDml.OrderIdRow> ctes = db.Ctes<CteDml.OrderIdRow>("big");
                ctes["big"].Body = db.From<OrderItem>("i2")
                    .Where<OrderItem>(i => i.Price > 60m)
                    .Select<OrderItem, CteDml.OrderIdRow>(i => new CteDml.OrderIdRow { OrderId = i.OrderId })
                    .Distinct();

                int affected = db.Update<ShopOrder>(db["o"])
                    .Set(o => o.Status, "VIP")
                    .Where(o => db.From<CteDml.OrderIdRow>(ctes["big", "b"])
                        .Where(b => b.OrderId == o.Id)
                        .Any())
                    .Execute();

                Assert.Equal(1, affected);

                List<string> vips = db.From<ShopOrder>("o")
                    .Where(o => o.Status == "VIP")
                    .Select(o => new { o.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("ORD-004", string.Join(",", vips));
            });
        }

        /// <summary>
        /// <b>DELETE 的 WHERE 子查询引用 CTE</b>（五库）：删掉「有高价明细的订单」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void DELETE_WHERE子查询引用CTE_五库真跑(DbEngine engine)
        {
            WithOrders(engine, db =>
            {
                CteSet<CteDml.OrderIdRow> ctes = db.Ctes<CteDml.OrderIdRow>("big");
                ctes["big"].Body = db.From<OrderItem>("i2")
                    .Where<OrderItem>(i => i.Price > 60m)
                    .Select<OrderItem, CteDml.OrderIdRow>(i => new CteDml.OrderIdRow { OrderId = i.OrderId })
                    .Distinct();

                int affected = db.Delete<ShopOrder>(db["o"])
                    .Where(o => db.From<CteDml.OrderIdRow>(ctes["big", "b"])
                        .Where(b => b.OrderId == o.Id)
                        .Any())
                    .Execute();

                Assert.Equal(1, affected);
                Assert.Equal(5L, db.From<ShopOrder>().Count());
            });
        }

        /// <summary>
        /// <b>渲染形态</b>：CTE 定义必须落在<b>语句首</b>（Oracle 除外，它要下沉），
        /// 且<b>只出现一次</b>（不能既在语句首又在子查询里）。
        /// <para>
        /// 这条守的是「上提」的实现细节：若哪天有人把定义又挂回子查询，
        /// 就会出现 <c>WITH … UPDATE … WHERE … (WITH …)</c> —— SQL Server 直接语法错，
        /// 而文本断言能在不连库的情况下先抓到。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void 渲染_CTE定义在语句首且只出现一次(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                CteSet<CteDml.OrderIdRow> ctes = db.Ctes<CteDml.OrderIdRow>("big");
                ctes["big"].Body = db.From<OrderItem>()
                    .Where<OrderItem>(i => i.Price > 60m)
                    .Select<OrderItem, CteDml.OrderIdRow>(i => new CteDml.OrderIdRow { OrderId = i.OrderId })
                    .Distinct();

                string sql = db.Update<ShopOrder>(db["o"])
                    .Set(o => o.Status, "VIP")
                    .Where(o => db.From<CteDml.OrderIdRow>(ctes["big", "b"])
                        .Where(b => b.OrderId == o.Id)
                        .Any())
                    .ToRendered().Sql;

                Assert.StartsWith("WITH ", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
                Assert.DoesNotContain("(WITH ", sql);
            }
        }

        /// <summary>
        /// <b>Oracle 渲染</b>：语句首不能有 WITH，定义必须下沉进 WHERE 的子查询。
        /// </summary>
        [Fact]
        public void 渲染_Oracle_CTE下沉进子查询()
        {
            using (WaahDBLContext db = CreateContext("Oracle"))
            {
                CteSet<CteDml.OrderIdRow> ctes = db.Ctes<CteDml.OrderIdRow>("big");
                ctes["big"].Body = db.From<OrderItem>()
                    .Where<OrderItem>(i => i.Price > 60m)
                    .Select<OrderItem, CteDml.OrderIdRow>(i => new CteDml.OrderIdRow { OrderId = i.OrderId })
                    .Distinct();

                string sql = db.Update<ShopOrder>(db["o"])
                    .Set(o => o.Status, "VIP")
                    .Where(o => db.From<CteDml.OrderIdRow>(ctes["big", "b"])
                        .Where(b => b.OrderId == o.Id)
                        .Any())
                    .ToRendered().Sql;

                Assert.False(sql.StartsWith("WITH ", StringComparison.Ordinal),
                    "Oracle 没有语句首 WITH，定义必须下沉。实际：" + sql);
                Assert.Contains("(WITH ", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
            }
        }

        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        private static WaahDBL.Dialect.IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return new WaahDBL.Providers.SqlServer.SqlServerDialect();
                case "PostgreSql": return new WaahDBL.Providers.PostgreSql.PostgreSqlDialect();
                case "MySql": return new WaahDBL.Providers.MySql.MySqlDialect();
                case "Oracle": return new WaahDBL.Providers.Oracle.OracleDialect();
                case "Sqlite": return new WaahDBL.Providers.Sqlite.SqliteDialect();
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static int CountOccurrences(string text, string value)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += value.Length;
            }
            return count;
        }
    }
}
