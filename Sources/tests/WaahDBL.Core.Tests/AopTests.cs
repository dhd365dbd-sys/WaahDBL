using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 执行期 AOP（<c>db.Aop.Executing</c> / <c>db.Aop.Executed</c>）—— Core 层验证。
    /// <para>
    /// 这一层验的是「机制」：事件何时触发、携带什么、改写怎么落地、异常怎么传播、
    /// 没有订阅者时会不会白付代价。真实驱动的耗时与行数由
    /// <c>WaahDBL.RealDb.Tests/27-Aop</c> 覆盖。
    /// </para>
    /// </summary>
    public class AopTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static DataTable BuildProbeTable()
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(string));
            table.Columns.Add("Name", typeof(string));
            table.Rows.Add("1", "one");
            table.Rows.Add("2", "two");
            return table;
        }

        // ─────────────────────────── 执行前 ───────────────────────────

        [Fact]
        public void Executing_带类别_SQL_与参数快照()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildProbeTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopExecutingEventArgs> seen = new List<AopExecutingEventArgs>();
                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e) { seen.Add(e); };

                db.From<AopProbeRow>("t").Where(r => r.Id == 1).Select(r => r).ToList();

                Assert.Single(seen);
                Assert.Equal(SqlStatementKind.Select, seen[0].Kind);
                Assert.Contains("SELECT", seen[0].Sql);
                Assert.Equal(CommandType.Text, seen[0].CommandType);

                // 参数快照：@p0 = 1（值是执行那一刻的值，不是渲染期占位）
                Assert.Single(seen[0].Parameters);
                Assert.Equal(1, Convert.ToInt32(seen[0].Parameters[0].Value));
                Assert.Contains("@", seen[0].Parameters[0].Name);
                Assert.Contains("=1", seen[0].ParametersText);
            }
        }

        [Fact]
        public void Executing_带本次执行的开始时间()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                DateTimeOffset beforeCall = DateTimeOffset.Now;
                DateTimeOffset? seenStart = null;
                DateTimeOffset inHandler = default(DateTimeOffset);

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e)
                {
                    inHandler = DateTimeOffset.Now;
                    seenStart = e.StartTime;
                };

                db.Ado.ExecuteNonQuery("DELETE FROM t");

                DateTimeOffset afterCall = DateTimeOffset.Now;

                Assert.NotNull(seenStart);

                // ① 不是默认值：漏赋值时是 0001-01-01，日志里会明显穿帮
                Assert.NotEqual(default(DateTimeOffset), seenStart.Value);

                // ② 落在真实调用窗口内（±1 分钟容差：CI 机器时钟粒度 / 虚拟化抖动）
                Assert.InRange(seenStart.Value, beforeCall.AddMinutes(-1), afterCall.AddMinutes(1));

                // ③ 处理器里读到的必须是"已经取好的真实时刻"，而不是等处理器跑完才补的
                //    —— 这也是取值点必须在 OnExecuting 之前的原因。
                Assert.True(seenStart.Value <= inHandler,
                    "StartTime 必须早于执行前处理器返回，实际 " + seenStart.Value.ToString("O")
                    + " 晚于处理器内的 " + inHandler.ToString("O"));

                // ④ 带本地时区偏移（不是裸 UtcNow ⇒ 日志里的时间与机器本地时间对得上）
                Assert.Equal(DateTimeOffset.Now.Offset, seenStart.Value.Offset);
            }
        }

        [Fact]
        public void Executing_改写SQL_驱动收到的是改写后的文本()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildProbeTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<string> executedSql = new List<string>();

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e)
                {
                    e.Sql = e.Sql + " /* traced */";
                };

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executedSql.Add(e.Sql); };

                db.From<AopProbeRow>("t").Select(r => r).ToList();

                // ① 驱动真的收到了改写后的 SQL（不是只在事件里改了个字段）
                Assert.Contains("/* traced */", connection.LastSql);

                // ② 执行后事件里看到的是**最终**文本（含改写），不是原始渲染结果
                Assert.Single(executedSql);
                Assert.Contains("/* traced */", executedSql[0]);
            }
        }

        // ─────────────────────────── 执行后 ───────────────────────────

        [Fact]
        public void Executed_非查询_带影响行数()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopExecutedEventArgs> seen = new List<AopExecutedEventArgs>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { seen.Add(e); };

                int affected = db.Ado.ExecuteNonQuery("DELETE FROM t");

                Assert.Equal(3, affected);
                Assert.Single(seen);
                Assert.Equal(3, seen[0].RowsAffected);
                Assert.Null(seen[0].RowsRead);       // 非查询没有"读取行数"
                Assert.Null(seen[0].Exception);
                Assert.True(seen[0].Succeeded);
                Assert.Equal(3, Convert.ToInt32(seen[0].Result));
                Assert.Equal(SqlStatementKind.Delete, seen[0].Kind);
            }
        }

        [Fact]
        public void Executed_查询_在读器释放后才触发且行数正确()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildProbeTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                int count = 0;
                int? rowsRead = null;

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e)
                {
                    count++;
                    rowsRead = e.RowsRead;
                };

                db.From<AopProbeRow>("t").Select(r => r).ToList();

                // 关键：事件在「读完 + 释放读器」之后才发（此时才知道读了多少行）
                Assert.Equal(1, count);
                Assert.Equal(2, rowsRead);
            }
        }

        [Fact]
        public void Executed_流式读只取一行_行数只统计真正Read的次数()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildProbeTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                int? rowsRead = null;
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { rowsRead = e.RowsRead; };

                // 只 Read 一次就关读器：行数必须是 1。
                // 这条盯的是「计数发生在 Read() 返回 true 的那一刻」——
                // 若改成在 ExecuteReader 返回时按 HasRows 猜、或在释放时按 RecordsAffected 取，
                // 都会得到 2（或 -1），那对"读了多少行"就是假的。
                using (DbDataReader reader = db.Ado.ExecuteReader("SELECT id FROM t"))
                {
                    Assert.True(reader.Read());
                    Assert.Equal("1", reader.GetValue(0));
                }

                Assert.Equal(1, rowsRead);
            }
        }

        [Fact]
        public void Executed_空结果集_行数为0而不是null()
        {
            FakeConnection connection = new FakeConnection();

            DataTable empty = new DataTable();
            empty.Columns.Add("Id", typeof(string));
            empty.Columns.Add("Name", typeof(string));
            connection.ReaderResult = empty;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int? rowsRead = null;
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { rowsRead = e.RowsRead; };

                Assert.Empty(db.From<AopProbeRow>("t").Select(r => r).ToList());
                Assert.Equal(0, rowsRead);
            }
        }

        [Fact]
        public void Executed_失败_带异常且原样抛出()
        {
            FakeConnection connection = new FakeConnection();
            connection.ExecuteThrows = new InvalidOperationException("boom");

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopExecutedEventArgs> seen = new List<AopExecutedEventArgs>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { seen.Add(e); };

                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.ExecuteNonQuery("DELETE FROM t"); });

                // 异常必须先原样抛给调用方（不能被 AOP 吞掉或替换）
                Assert.Equal("boom", error.Message);

                // 同时执行后事件也要能看到它（否则日志里这类失败完全不可见）
                Assert.Single(seen);
                Assert.Same(error, seen[0].Exception);
                Assert.False(seen[0].Succeeded);
            }
        }

        [Fact]
        public void 前后事件共享State()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                object marker = null;

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e)
                {
                    e.State["scope"] = "req-42";
                };

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e)
                {
                    marker = e.State["scope"];
                };

                db.Ado.ExecuteNonQuery("DELETE FROM t");

                Assert.Equal("req-42", marker);
            }
        }

        // ─────────────────────────── 起止时间 ───────────────────────────

        /// <summary>
        /// <b>三个时间数必须彼此自洽</b>：<c>EndTime - StartTime == Elapsed</c>。
        /// <para>
        /// 这条盯的是「结束时间不是结束时再取一次墙钟」这个选择：
        /// 若改成再取一次 <c>DateTimeOffset.Now</c>，两次取时间之间的误差会让
        /// 「EndTime 减 StartTime」与「报出的 Elapsed」对不上 —— 同一个事件里的三个数互相打脸，
        /// 而且服务器校时把钟往回拨时 EndTime 会跑到 StartTime 之前（日志看起来像穿越）。
        /// </para>
        /// </summary>
        [Fact]
        public void Executed_起止时间与耗时三者自洽()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;

            using (WaahDBLContext db = CreateContext(connection))
            {
                AopExecutedEventArgs seen = null;
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { seen = e; };

                db.Ado.ExecuteNonQuery("DELETE FROM t");

                Assert.NotNull(seen);
                Assert.True(seen.Elapsed >= TimeSpan.Zero);

                Assert.Equal(seen.StartTime + seen.Elapsed, seen.EndTime);
                Assert.Equal(seen.Elapsed, seen.EndTime - seen.StartTime);
                Assert.True(seen.EndTime >= seen.StartTime);
            }
        }

        /// <summary>
        /// <b>执行后的开始时间就是执行前那一刻</b>（不是重新取的）：配对的两条日志能串成一次调用。
        /// </summary>
        [Fact]
        public void Executed_沿用执行前那一刻的开始时间()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopExecutingEventArgs> befores = new List<AopExecutingEventArgs>();
                List<AopExecutedEventArgs> afters = new List<AopExecutedEventArgs>();

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e) { befores.Add(e); };
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { afters.Add(e); };

                db.Ado.ExecuteNonQuery("DELETE FROM t");

                Assert.Single(befores);
                Assert.Single(afters);

                // 同一个值：后事件继承前事件的开始时刻，而不是各自取一次
                Assert.Equal(befores[0].StartTime, afters[0].StartTime);

                // 中间那条 SQL 确实是在这两个时刻之间执行的
                Assert.True(afters[0].EndTime >= afters[0].StartTime);
            }
        }

        /// <summary>
        /// <b>查询的结束时间在读器释放那一刻</b>，不是「首行就绪」那一刻。
        /// <para>
        /// 手法：拿到读器后先握着不放（<see cref="Thread.Sleep(int)"/> 30ms），再释放。
        /// 若框架在 <c>ExecuteReader</c> 返回时就结算，耗时里不会有这 30ms ——
        /// 大结果集的耗时会被低报一个数量级，对慢查询监控是<b>误导</b>。
        /// </para>
        /// </summary>
        [Fact]
        public void Executed_查询_结束时间在读器释放那一刻()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = BuildProbeTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                AopExecutedEventArgs seen = null;
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { seen = e; };

                DateTimeOffset beforeDispose;

                using (DbDataReader reader = db.Ado.ExecuteReader("SELECT id FROM t"))
                {
                    Assert.True(reader.Read());

                    // 还没释放 ⇒ 事件根本没发（行数与耗时都还不知道）
                    Assert.Null(seen);

                    Thread.Sleep(30);
                    beforeDispose = DateTimeOffset.Now;
                }

                Assert.NotNull(seen);

                // 握着读器的这 30ms 必须算进去（阈值留 5ms 余量防计时器粒度）
                Assert.True(seen.Elapsed >= TimeSpan.FromMilliseconds(25),
                    "Elapsed 少算了读器持有时间：" + seen.Elapsed.TotalMilliseconds.ToString("0.###") + "ms");

                // 开始时刻在「握着读器」之前、结束时刻在释放之后 ⇒ 起止时间覆盖了整个读过程。
                // 若开始时间被改成在释放时才取（后事件自己取一次现在），这里会红。
                Assert.True(seen.StartTime < beforeDispose,
                    "StartTime 晚于释放前一刻 " + beforeDispose.ToString("O") + "，说明不是在执行开始时取的");
                Assert.True(seen.EndTime >= beforeDispose);

                // 依旧自洽
                Assert.Equal(seen.StartTime + seen.Elapsed, seen.EndTime);
            }
        }

        // ─────────────────────────── 语句类别 ───────────────────────────

        [Fact]
        public void 各类写入路径的类别_由调用方显式声明()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<SqlStatementKind> kinds = new List<SqlStatementKind>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { kinds.Add(e.Kind); };

                // 实体直传（D194 起是唯一写法）：单实体用 Values(row)，批量用 Values(rows)。
                db.InsertInto<AopProbeRow>()
                    .Columns(r => new { r.Id, r.Name })
                    .Values(new AopProbeRow { Id = 1, Name = "a" })
                    .Execute();
                db.Update<AopProbeRow>().Set(r => r.Name, "b").Where(r => r.Id == 1).Execute();
                db.Delete<AopProbeRow>().Where(r => r.Id == 1).Execute();

                // 枚举数组用字符串比：xUnit 的 Assert.Equal(T[], T[]) 要求 T : IEquatable
                Assert.Equal("Insert,Update,Delete", string.Join(",", kinds));
            }
        }

        /// <summary>
        /// <b>裸 SQL 按首关键字推断</b>；同时钉住这条路的<b>已知局限</b>：
        /// <c>WITH … DELETE</c>（数据修改型 CTE）首个关键字是 <c>WITH</c>，会被判成 Select。
        /// <para>
        /// 之所以接受这个局限：裸 SQL 无从得知真实意图；要准确请走查询链/写入链
        /// （那边类别是<b>调用方显式声明</b>的，编译期强制）。这条用例把边界写死，
        /// 将来若改成更强推断，这里会红并提醒更新文档。
        /// </para>
        /// </summary>
        [Fact]
        public void 裸SQL_按首关键字推断_并记录已知局限()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<SqlStatementKind> kinds = new List<SqlStatementKind>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { kinds.Add(e.Kind); };

                db.Ado.ExecuteSql("UPDATE t SET a = 1");
                db.Ado.ExecuteSql("  /* hint */ CREATE TABLE t2 (id int)");
                db.Ado.ExecuteSql("WITH x AS (SELECT 1 AS a) DELETE FROM t");

                Assert.Equal("Update,Ddl,Select", string.Join(",", kinds));
            }
        }

        [Fact]
        public void 存储过程_类别是Procedure()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopExecutedEventArgs> seen = new List<AopExecutedEventArgs>();
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { seen.Add(e); };

                db.Ado.Proc("usp_x").In("@a", 1).Execute();

                Assert.Single(seen);
                Assert.Equal(SqlStatementKind.Procedure, seen[0].Kind);
                Assert.Equal(CommandType.StoredProcedure, seen[0].CommandType);
            }
        }

        // ─────────────────────────── 开销与边界 ───────────────────────────

        [Fact]
        public void 没有订阅者时_命令不被包装()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                // 没有订阅者 ⇒ 返回驱动真实命令（零开销路径）
                using (DbCommand plain = db.Ado.CreateCommand("SELECT 1"))
                {
                    Assert.False(plain is AopDbCommand);
                }

                EventHandler<AopExecutedEventArgs> handler = delegate(object s, AopExecutedEventArgs e) { };
                db.Aop.Executed += handler;

                using (DbCommand wrapped = db.Ado.CreateCommand("SELECT 1"))
                {
                    Assert.True(wrapped is AopDbCommand);

                    // 剥掉包装能取回真实命令（XML 读器等专有路径靠它）
                    Assert.False(AopDbCommand.Unwrap(wrapped) is AopDbCommand);
                }

                db.Aop.Executed -= handler;

                using (DbCommand again = db.Ado.CreateCommand("SELECT 1"))
                {
                    Assert.False(again is AopDbCommand);
                }
            }
        }

        /// <summary>
        /// <b>包装命令的 <c>Transaction</c> setter 必须真的转发</b>。
        /// <para>
        /// 现在框架自己在<b>包装之前</b>就把事务挂到真实命令上，所以这条转发平时用不到；
        /// 但 <c>db.Ado.CreateCommand</c> 是公开的 —— 用户完全可能自己赋值事务（再交给
        /// <c>UpdateDataset</c>）。setter 不转发时<b>看不出任何异常</b>：命令照样能跑，
        /// 只是跑到事务外去了。所以用"先置 null 再挂回"来钉住它。
        /// </para>
        /// </summary>
        [Fact]
        public void 包装命令_事务setter转发到真实命令()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction transaction = db.BeginTransaction())
            {
                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e) { };

                // WaahDBLTransaction 是事务句柄，不是 DbTransaction 本身；
                // 这里要赋给 command.Transaction，得取驱动那一层的事务对象。
                DbTransaction raw = connection.ActiveTransaction;

                using (DbCommand command = db.Ado.CreateCommand("DELETE FROM t"))
                {
                    DbCommand inner = AopDbCommand.Unwrap(command);

                    command.Transaction = null;
                    Assert.Null(inner.Transaction);

                    command.Transaction = raw;
                    Assert.Same(raw, inner.Transaction);
                }

                transaction.Rollback();
            }
        }

        [Fact]
        public void 同一条命令执行两次_事件触发两次()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int executing = 0;
                int executed = 0;

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e) { executing++; };
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executed++; };

                // UpdateDataset / 批量分块就是这样复用同一条命令的：参数每次会被重绑，
                // 事件必须按执行次数触发（而不是按命令个数）。
                using (DbCommand command = db.Ado.CreateCommand("DELETE FROM t"))
                {
                    command.ExecuteNonQuery();
                    command.ExecuteNonQuery();
                }

                Assert.Equal(2, executing);
                Assert.Equal(2, executed);
            }
        }

        [Fact]
        public void 执行前处理器抛异常_原样上抛且不执行SQL()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                bool executedEventFired = false;

                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e)
                {
                    throw new NotSupportedException("handler failed");
                };

                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executedEventFired = true; };

                Assert.Throws<NotSupportedException>(delegate { db.Ado.ExecuteNonQuery("DELETE FROM t"); });

                // ① SQL 一次都没发出去（不能"处理器挂了、SQL 照跑"）
                Assert.Empty(connection.SqlLog);

                // ② 也不该补一条"已执行"（执行根本没发生）
                Assert.False(executedEventFired);
            }
        }

        [Fact]
        public void 事务内执行_命令仍挂在事务上()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction transaction = db.BeginTransaction())
            {
                db.Aop.Executing += delegate(object s, AopExecutingEventArgs e) { };

                db.Ado.ExecuteNonQuery("DELETE FROM t");

                // AOP 包装必须原样转发 Transaction —— 转发漏了会让命令跑到事务外（静默提交）。
                Assert.Same(connection.ActiveTransaction, connection.LastCommandTransaction);

                transaction.Rollback();
            }
        }
    }

    /// <summary>AOP 用例用的实体探针（表名只为生成 SQL，假连接不建表）。</summary>
    [Table("t_aop", Schema = "dbo")]
    public class AopProbeRow
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 20)]
        public string Name { get; set; }
    }
}
