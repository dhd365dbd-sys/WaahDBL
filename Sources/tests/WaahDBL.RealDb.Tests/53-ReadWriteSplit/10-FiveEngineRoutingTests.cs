using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.ReadWriteSplit
{
    /// <summary>
    /// <b>5 引擎路由矩阵</b>（D288）—— 把 SQLite 上验证过的路由逻辑跑遍五家。
    /// <para>
    /// <b>为什么这个文件必须存在</b>：路由逻辑本身与方言无关（选连接串），但
    /// 「临时表」「事务」「标识符折叠」在每个引擎上行为不同。只在 SQLite 上验证，
    /// 等于假设其余四家与它同构 —— 那不是验证，是推测。
    /// </para>
    /// <para>
    /// <b>怎么在 5 引擎上造"主/从"</b>：用假的连接串标记（<c>A-writer</c> / <c>A-r1</c>）
    /// 交给 <c>ConnectionFactory</c>，工厂<b>忽略参数</b>、一律返回真库连接。
    /// 这样"路由选了哪条"可观测，而 SQL 又能真跑。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class FiveEngineRoutingTests
    {
        private const string WriterMark = "A-writer";
        private const string ReplicaMark = "A-r1";

        /// <summary>造一个"假串 → 真库"的上下文。</summary>
        private static WaahDBLContext CreateRoutedContext(
            DbEngine engine, RoutingPolicyBase policy, List<string> opened, WaahDBLContext probe)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = probe.Options.Dialect;
            options.ConnectionString = probe.Options.ConnectionString;
            options.RoutingPolicy = policy;

            Func<string, System.Data.Common.DbConnection> realFactory = probe.Options.ConnectionFactory;
            string realConnectionString = probe.Options.ConnectionString;

            options.ConnectionFactory = delegate (string cs)
            {
                opened.Add(cs);
                return realFactory(realConnectionString);
            };

            return new WaahDBLContext(options);
        }

        private static FactoryPolicy BuildPolicy()
        {
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", WriterMark, new NamedConnection("A从1", ReplicaMark)));
            return policy;
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 读语句_走副本(DbEngine engine)
        {
            using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
            {
                List<string> opened = new List<string>();

                using (WaahDBLContext db = CreateRoutedContext(engine, BuildPolicy(), opened, probe))
                {
                    db.SetRoute(new FactoryScope { Factory = "A" });
                    db.From<Scratch>("s").ToList();

                    Assert.Contains("·A从", db.LastTargetName);
                    Assert.Contains(ReplicaMark, opened);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 写语句_走写主(DbEngine engine)
        {
            using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
            {
                List<string> opened = new List<string>();

                using (WaahDBLContext db = CreateRoutedContext(engine, BuildPolicy(), opened, probe))
                {
                    db.SetRoute(new FactoryScope { Factory = "A" });

                    // 0 行的 DELETE —— 是写语句，但不改数据（不会污染共享 scratch）
                    db.Delete<Scratch>().Where(x => x.Id < 0).Execute();

                    Assert.Equal("A·写", db.LastTargetName);
                    Assert.Contains(WriterMark, opened);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内的读_也走写主(DbEngine engine)
        {
            using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
            {
                List<string> opened = new List<string>();

                using (WaahDBLContext db = CreateRoutedContext(engine, BuildPolicy(), opened, probe))
                {
                    db.SetRoute(new FactoryScope { Factory = "A" });

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.From<Scratch>("s").ToList();
                        tx.Commit();
                    }

                    // 事务内的读必须走事务连接（= 写主）
                    Assert.Equal("A·写", db.LastTargetName);
                    Assert.DoesNotContain(ReplicaMark, opened);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void UseMaster_覆盖为写主(DbEngine engine)
        {
            using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
            {
                List<string> opened = new List<string>();

                using (WaahDBLContext db = CreateRoutedContext(engine, BuildPolicy(), opened, probe))
                {
                    db.SetRoute(new FactoryScope { Factory = "A" });

                    db.UseMaster().From<Scratch>("s").ToList();

                    Assert.Equal("A·写", db.LastTargetName);
                    Assert.DoesNotContain(ReplicaMark, opened);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void UseSlaver_覆盖为副本(DbEngine engine)
        {
            using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
            {
                List<string> opened = new List<string>();

                using (WaahDBLContext db = CreateRoutedContext(engine, BuildPolicy(), opened, probe))
                {
                    db.SetRoute(new FactoryScope { Factory = "A" });

                    db.UseSlaver().From<Scratch>("s").ToList();

                    Assert.Contains("·A从", db.LastTargetName);
                    Assert.Contains(ReplicaMark, opened);
                }
            }
        }

        /// <summary>
        /// <b>临时表的查询必须走写主</b>（5 引擎）。
        /// <para>
        /// 这是 D288 里最容易在方言边界上翻车的一条：Oracle 的临时表是 <b>GTT</b>
        /// （schema 里的持久对象，`ON COMMIT PRESERVE ROWS`），其余四家是会话级；
        /// 但「只在创建它的连接上可见」这一点相同 —— 走副本就是表不存在。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表的查询_在5引擎都强制主库(DbEngine engine)
        {
            using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
            {
                List<string> opened = new List<string>();

                using (WaahDBLContext db = CreateRoutedContext(engine, BuildPolicy(), opened, probe))
                {
                    db.SetRoute(new FactoryScope { Factory = "A" });

                    using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_order").Create())
                    {
                        // 空表也能查 —— 要验的是"走了哪条连接"，不是数据
                        db.From<ShopOrder>(hot).ToList();

                        Assert.Equal("A·写", db.LastTargetName);
                        Assert.DoesNotContain(ReplicaMark, opened);
                    }
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 未配策略_全部走主库(DbEngine engine)
        {
            using (WaahDBLContext probe = RealDbTargets.CreateContext(engine))
            {
                List<string> opened = new List<string>();

                WaahDBLOptions options = new WaahDBLOptions();
                options.Dialect = probe.Options.Dialect;
                options.ConnectionString = probe.Options.ConnectionString;

                Func<string, System.Data.Common.DbConnection> realFactory = probe.Options.ConnectionFactory;
                string realConnectionString = probe.Options.ConnectionString;

                options.ConnectionFactory = delegate (string cs)
                {
                    opened.Add(cs);
                    return realFactory(realConnectionString);
                };

                using (WaahDBLContext db = new WaahDBLContext(options))
                {
                    db.From<Scratch>("s").ToList();

                    // 无策略 → 只走 ConnectionString（同一个真实串）
                    Assert.All(opened, cs => Assert.Equal(realConnectionString, cs));
                }
            }
        }
    }
}
