using System;
using System.Collections.Generic;
using System.Data;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 流式读取（D236）的行为契约。
    /// <para>
    /// 这组用例钉的不是「能不能出数据」，而是<b>语义边界</b>——三件最容易写错、也最容易事后
    /// 说不清的事：<b>什么时候执行</b>（调用点 vs 枚举点）、<b>枚举几次执行几次</b>、
    /// <b>读器什么时候释放</b>。它们都用假连接的 <c>ExecutedCount</c> / 显式断言来钉，
    /// 不依赖任何引擎行为。
    /// </para>
    /// </summary>
    public class StreamReadTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        private static DataTable BuildOrderRows()
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("lot_no", typeof(string));
            table.Columns.Add("qty", typeof(decimal));
            table.Columns.Add("created_at", typeof(DateTime));
            table.Columns.Add("status", typeof(string));

            table.Rows.Add(1, "A", 10m, new DateTime(2026, 1, 1), "Pending");
            table.Rows.Add(2, "B", 20m, new DateTime(2026, 1, 2), "Paid");
            table.Rows.Add(3, "C", 30m, new DateTime(2026, 1, 3), "Paid");

            return table;
        }

        private static DataTable BuildTwoColumnRows()
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Columns.Add("qty", typeof(decimal));

            table.Rows.Add(1, 10m);
            table.Rows.Add(2, 20m);
            table.Rows.Add(3, 30m);

            return table;
        }

        // ─────────────────── ① 数据正确性 ───────────────────

        /// <summary>
        /// 流式与缓冲必须<b>逐行等价</b>：同一份数据，<c>Stream()</c> 与 <c>ToList()</c>
        /// 得到的行数、顺序、字段值完全一致。
        /// <para>
        /// 这条防的是「流式路径悄悄少映射一列 / 少一行」——两条路径共用
        /// <c>EntityReader.ReadCurrent</c>，所以只要映射逻辑不分叉，它就恒成立。
        /// </para>
        /// </summary>
        [Fact]
        public void Stream_逐行产出_与ToList结果一致()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<OrderProbe> buffered = db.From<OrderProbe>().ToList();

                // 换一份新的读器数据源：ToList 已经把 DataTableReader 走到底了。
                connection.ReaderResult = BuildOrderRows();

                List<OrderProbe> streamed = new List<OrderProbe>();
                foreach (OrderProbe row in db.From<OrderProbe>().Stream())
                {
                    streamed.Add(row);
                }

                Assert.Equal(buffered.Count, streamed.Count);
                for (int i = 0; i < buffered.Count; i++)
                {
                    Assert.Equal(buffered[i].Id, streamed[i].Id);
                    Assert.Equal(buffered[i].LotNo, streamed[i].LotNo);
                    Assert.Equal(buffered[i].Qty, streamed[i].Qty);
                    Assert.Equal(buffered[i].CreatedAt, streamed[i].CreatedAt);
                    Assert.Equal(buffered[i].Status, streamed[i].Status);
                }
            }
        }

        /// <summary>空结果集：一次都不产出，也不抛。</summary>
        [Fact]
        public void Stream_空结果_零行且不抛()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = new DataTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                int count = 0;
                foreach (OrderProbe row in db.From<OrderProbe>().Stream())
                {
                    count++;
                }

                Assert.Equal(0, count);
            }
        }

        /// <summary>
        /// 投影链（匿名类型）同样可流 —— 这条覆盖 <c>ProjectionBuilder.Stream()</c>，
        /// 它的逐行物化走的是与实体链<b>不同</b>的分支（构造参数序 vs 属性赋值）。
        /// </summary>
        [Fact]
        public void Stream_投影链_匿名类型可流()
        {
            FakeConnection connection = new FakeConnection();
            // ★ 投影只选了两列 ⇒ 读器也必须是两列（物化按列序号取值，不是按列名）。
            connection.ReaderResult = BuildTwoColumnRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                decimal total = 0m;
                int rows = 0;

                foreach (var row in db.From<OrderProbe>("o")
                    .Select(o => new { o.Id, o.Qty })
                    .Stream())
                {
                    total += row.Qty;
                    rows++;
                }

                Assert.Equal(3, rows);
                Assert.Equal(60m, total);
            }
        }

        // ─────────────────── ② 执行时机（调用点 vs 枚举点）───────────────────

        /// <summary>
        /// <b>★ 核心契约</b>：<c>Stream()</c> <b>本身不发 SQL</b>，第一次 <c>MoveNext</c> 才发。
        /// <para>
        /// 这条与「渲染不推迟」是一对：SQL 在调用点就渲染好（守卫已跑），但<b>执行</b>推迟到枚举。
        /// 写反了就是两种灾难 —— 全部推迟 ⇒ 构建期错误漏到 foreach；
        /// 全部提前 ⇒ 拿到的只能是 List，不叫流式。
        /// </para>
        /// </summary>
        [Fact]
        public void Stream_调用点不执行_首次枚举才执行()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                IEnumerable<OrderProbe> stream = db.From<OrderProbe>().Stream();

                Assert.Equal(0, connection.ExecutedCount);

                using (IEnumerator<OrderProbe> enumerator = stream.GetEnumerator())
                {
                    Assert.Equal(0, connection.ExecutedCount);
                    Assert.True(enumerator.MoveNext());
                    Assert.Equal(1, connection.ExecutedCount);
                }
            }
        }

        /// <summary>
        /// <b>★ 与 EF Core 的 <c>AsEnumerable()</c> 同口径</b>：枚举两次就查两次库。
        /// <para>
        /// 这条用例存在的意义是<b>把「重复枚举 = 重复执行」写进契约</b>，而不是当成实现细节。
        /// 将来若有人想改成「第二次直接抛」（NHibernate 口径）或「缓存结果」，
        /// 会先在这里红，然后必须显式改判据 + 改文档，而不是静默改变成本特性。
        /// </para>
        /// </summary>
        [Fact]
        public void Stream_枚举两次_执行两次()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                IEnumerable<OrderProbe> stream = db.From<OrderProbe>().Stream();

                foreach (OrderProbe row in stream)
                {
                    // 走一遍
                }

                connection.ReaderResult = BuildOrderRows();

                foreach (OrderProbe row in stream)
                {
                    // 再走一遍
                }

                Assert.Equal(2, connection.ExecutedCount);
            }
        }

        // ─────────────────── ③ 读器生命周期 ───────────────────

        /// <summary>
        /// <b>★ 提前 break 后，同一个 Context 必须还能用</b>。
        /// <para>
        /// 这条直接验「迭代器里的 <c>using</c> 被编译器展开成 <c>try/finally</c>」这件事：
        /// 若读器没被释放，读器计数不会归零 ⇒ 后面这条 <c>ToList()</c> 会撞上 D236 的排他守卫。
        /// 也就是说它验的是守卫<b>与</b>释放，一举两得。
        /// </para>
        /// </summary>
        [Fact]
        public void Stream_提前break_读器释放_同Context可继续查询()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                foreach (OrderProbe row in db.From<OrderProbe>().Stream())
                {
                    Assert.Equal(1, row.Id);
                    break;   // ← 关键：只读一行就走
                }

                connection.ReaderResult = BuildOrderRows();

                List<OrderProbe> after = db.From<OrderProbe>().ToList();
                Assert.Equal(3, after.Count);
            }
        }

        /// <summary>
        /// 循环体里再发查询 ⇒ <b>明确报错并给出三条出路</b>，而不是让驱动抛
        /// 「已有打开的数据读取器」（各家文案还不一样）。
        /// </summary>
        [Fact]
        public void Stream_循环内再发查询_抛出带出路的错误()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    foreach (OrderProbe row in db.From<OrderProbe>().Stream())
                    {
                        // 典型误用：一边流式读，一边顺手又查一条。
                        db.From<OrderProbe>().ToList();
                    }
                });

                // 报文必须点名「怎么改」，不是只说「不行」。
                Assert.Contains("流式读器", ex.Message);
                Assert.Contains("ToList", ex.Message);
                Assert.Contains("另一个 WaahDBLContext", ex.Message);
            }
        }

        /// <summary>
        /// 异常抛出后读器同样要被释放 —— 迭代器的 <c>finally</c> 在异常路径上也跑。
        /// </summary>
        [Fact]
        public void Stream_循环内抛异常_读器仍被释放()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    foreach (OrderProbe row in db.From<OrderProbe>().Stream())
                    {
                        throw new InvalidOperationException("业务代码炸了");
                    }
                });

                connection.ReaderResult = BuildOrderRows();

                // 若读器泄漏，这里会撞排他守卫。
                Assert.Equal(3, db.From<OrderProbe>().ToList().Count);
            }
        }

        // ─────────────────── ④ 构建期否决不被推迟 ───────────────────

        /// <summary>
        /// <b>★ 渲染不推迟</b>：非法 SQL 在 <c>Stream()</c> <b>调用点</b>就抛，
        /// 不会等到 <c>foreach</c>。
        /// <para>
        /// 判据用「<c>Sql.Func.Grouping</c> 出现在没有分组元素的查询里」——它由
        /// <c>StatementCompiler</c> 里的 <c>GroupingFunctionGuard</c>（<c>GuardSet.SelectChain</c>）
        /// 在<b>渲染期</b>判，不在 <c>Select()</c> 建链期判。
        /// 所以这条能精确区分「渲染提前了」还是「渲染被推到了枚举时」：
        /// 若渲染也推迟，<c>Stream()</c> 会安然返回，错误落到 foreach 里。
        /// </para>
        /// </summary>
        [Fact]
        public void Stream_非法SQL在调用点抛_不拖到枚举()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildOrderRows();

            using (WaahDBLContext db = CreateContext(connection))
            {
                // ★ 断言的是「Stream() 这一句」就抛 —— 注意 delegate 里没有任何枚举动作。
                Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Select(o => new { Id = o.Id, G = Sql.Func.Grouping(o.Id) })
                        .Stream();
                });

                // 渲染期就抛了 ⇒ 一条 SQL 都没发出去。
                Assert.Equal(0, connection.ExecutedCount);
            }
        }
    }
}
