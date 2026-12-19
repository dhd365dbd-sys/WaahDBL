using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>[Column(Length)]</c> 守卫在各条写入通道上的覆盖情况</b>（P43 复核）。
    /// <para>
    /// <b>核实结论（与最初的判断不同，如实记下来）</b>：
    /// 「<c>ExecuteBulk()</c> 被驱动静默截断」<b>对插入通道不成立</b> ——
    /// <c>InsertBuilder.Values(IEnumerable&lt;T&gt;)</c> 会<b>立刻</b>为每一行建参数节点
    /// （<c>AppendRow → ParameterCollector.Add</c>），而长度守卫正在那里。
    /// 也就是说「插入」的两条出口（多行 VALUES / 原生通道）在<b>构造参数节点</b>这一步就已经同命运，
    /// 原生通道不经过绑定这件事不影响判定 —— 判定发生在更早的构造期。
    /// </para>
    /// <para>
    /// <b>真正漏掉的是 L3 staging 那条路</b>（批量 UPDATE / DELETE / Upsert 的
    /// 「临时表 + 灌数 + 单次落目标」）：那里的实体集合<b>不进参数收集器</b>，
    /// 值由 <c>BulkLoad</c>（SqlBulkCopy / COPY / 数组绑定 / 多行 INSERT）直接写进窄 staging 表，
    /// 而窄 staging 列就是目标列的真实宽度 ⇒ 超长值被<b>静默截断</b>后写进业务表。
    /// 同一份数据走单行 <c>Execute()</c> 是构建期否决 —— 「同一不变式两个出口只修一个」。
    /// </para>
    /// </summary>
    public class BulkColumnLengthGuardTests
    {
        [Table("t_len_probe")]
        public class LenProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            /// <summary>条码列：声明 8 字符。</summary>
            [Column(Name = "sn", Length = 8)]
            public string Sn { get; set; }
        }

        /// <summary>
        /// 「有原生批量通道」的方言：<see cref="IBulkInsertDialect.BulkInsert"/> 一旦被调用就抛 ——
        /// 用来证明「超长值根本没走到驱动」。
        /// </summary>
        private sealed class NativeChannelDialect : TestDialect, IBulkInsertDialect
        {
            public int BulkInsertCalls;

            public int BulkInsert(
                DbConnection connection, DbTransaction transaction, string schema,
                string tableName, IList<ColumnInfo> columns, IList<object> entities)
            {
                BulkInsertCalls++;
                throw new InvalidOperationException(
                    "超长值走到了驱动通道 —— 真库上这一步就是「静默截断」。");
            }
        }

        /// <summary>
        /// <b>插入通道</b>：超长值在 <c>.Values(...)</c> 阶段就被拒（<c>ParameterCollector</c> 那条守卫），
        /// 既不会发 SQL、也不会碰驱动通道。
        /// <para>
        /// 这条用例的价值是<b>钉住现在的行为</b>：将来若有人为了性能把 <c>Values()</c> 改成惰性建节点，
        /// 插入的批量通道就会失去这层保护，本用例会立刻变红（<c>BulkInsertCalls</c> 会变成 1）。
        /// </para>
        /// </summary>
        [Fact]
        public void 批量插入_超长SN_构造期否决_且不碰驱动通道()
        {
            NativeChannelDialect dialect = new NativeChannelDialect();
            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<LenProbe>()
                        .Values(new[]
                        {
                            new LenProbe { Id = 1, Sn = "SN000001" },          // 恰好 8：合法
                            new LenProbe { Id = 2, Sn = "SN000002-EXCEEDED" }  // 17 字符：必须否决
                        })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });
                });

                Assert.Contains("sn", ex.Message);
                Assert.Contains("17", ex.Message);

                // ★ 一条 SQL 都没发，驱动通道一次都没被调用。
                Assert.Equal(0, dialect.BulkInsertCalls);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>L3 staging 通道</b>（批量更新）：超长值必须在<b>灌数之前</b>被拒。
        /// <para>
        /// 修前：<c>BulkLoad</c> 把 17 字符写进 8 字符的窄 staging 列 ——
        /// SS / PG / Oracle / SQLite 静默截断，随后 UPDATE 把截断后的值写进业务表，
        /// 而 API 报「成功 1 行」。
        /// </para>
        /// </summary>
        [Fact]
        public void 批量更新_L3灌数_超长值同样否决()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 3;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new L3TestBulkDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Update<LenProbe>()
                        .Set(x => x.Sn)
                        .BulkThreshold(1)          // 强制走 L3（staging + 灌数 + 单次 UPDATE）
                        .Values(new List<LenProbe>
                        {
                            new LenProbe { Id = 1, Sn = "SN000001-TOO-LONG" }
                        })
                        .Execute();
                });

                Assert.Contains("批量 UPDATE", ex.Message);
                Assert.Contains("sn", ex.Message);

                // 落目标那条 UPDATE 绝不该发出（否则截断后的脏值已经进业务表了）。
                Assert.DoesNotContain(
                    connection.SqlLog,
                    delegate(string sql) { return sql.StartsWith("UPDATE", StringComparison.Ordinal); });
            }
        }
        /// <summary>
        /// <b>有 Upsert 临时表通道</b>的方言替身：<see cref="IUpsertBulkDialect"/> 一旦被调用就计数。
        /// <para>
        /// 只实现「建/删 staging + 灌数」三件事 —— 守卫必须在灌数<b>之前</b>抛，
        /// 所以 MERGE 那一步（需要 UpsertNode 渲染）永远走不到，替身不必支持它。
        /// </para>
        /// </summary>
        private sealed class UpsertBulkTestDialect : TestDialect, IUpsertBulkDialect
        {
            public int BulkLoadCalls;

            bool IUpsertBulkDialect.StagingDdlImplicitCommit
            {
                get { return false; }
            }

            string IUpsertBulkDialect.NewStagingTableName()
            {
                return "#upd_staging";
            }

            string IUpsertBulkDialect.RenderCreateStagingTable(
                string target, string tempTableName, IList<ColumnInfo> columns)
            {
                return "CREATE TABLE " + tempTableName;
            }

            string IUpsertBulkDialect.RenderDropStagingTable(string tempTableName)
            {
                return "DROP TABLE " + tempTableName;
            }

            void IUpsertBulkDialect.BulkLoad(
                DbConnection connection, DbTransaction transaction,
                string tempTableName, IList<ColumnInfo> columns, IList<object> entities)
            {
                BulkLoadCalls++;
            }
        }

        /// <summary>
        /// <b>Upsert 的临时表通道</b>（<c>UseTempDB = true</c>）：超长值必须在<b>灌数之前</b>被拒（B10）。
        /// <para>
        /// <b>这是本轮核实出的真缺口</b>：<c>UpsertBuilder.Values(...)</c> 只把实体存进列表
        /// （不像 <c>InsertBuilder.Values</c> 那样立刻建参数节点），而临时表通道把它们直接交给
        /// <c>BulkLoad</c> —— 这条路上既没有 <c>ParameterCollector</c> 的守卫，
        /// 也没有 <c>DmlBulkExecutor</c> 里那道 staging 守卫（那是 L3 批量 UPDATE/DELETE 的路径）。
        /// 同位置本来就有两道姊妹守卫（<c>ConverterBulkGuard</c> / <c>EmptyStringWriteGuard</c>），
        /// 唯独 Length 缺了 —— 与 P43 的「同一不变式多出口」同形。
        /// </para>
        /// </summary>
        [Fact]
        public void Upsert临时表通道_超长值在灌数前否决()
        {
            UpsertBulkTestDialect dialect = new UpsertBulkTestDialect();
            dialect.Capabilities.SupportsUpsert = true;
            dialect.Capabilities.SupportsUpsertSkipUnchanged = false;

            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Upsert<LenProbe>()
                        .Values(new LenProbe { Id = 1, Sn = "SN000001-TOO-LONG" })
                        .Config(c => c.UseTempDB = true)
                        .Execute();
                });

                Assert.Equal("Column.Length", ex.Feature);
                Assert.Contains("Upsert 批量", ex.Message);
                Assert.Contains("sn", ex.Message);

                // ★ 一次灌数都没发生：拦截必须早于 BulkLoad。
                Assert.Equal(0, dialect.BulkLoadCalls);
            }
        }

        /// <summary>
        /// <b>值审计把值改长 ⇒ 同样否决</b>（B10 的第二半：守卫看的是原值，发出去的是审计值）。
        /// <para>
        /// 场景：<c>db.Aop.AuditValue</c> 把 8 字符的 SN 改写成 30 字符（脱敏 / 加前缀 / 加密后再拼）。
        /// 修前：参数通道的守卫在 <c>ParameterCollector.Add</c> 上，那一步读的是<b>原值</b>；
        /// 审计在 <c>ApplyAuditValues</c> 里直接改 <c>ParamNode.Value</c> —— 绕过了守卫。
        /// 真库上驱动按列宽截断，用户以为改写后的值落库了，实际只落了前半截。
        /// </para>
        /// <para>
        /// 判据取在 <c>ToRendered()</c>（渲染期就抛，连一条 SQL 都不会发）。
        /// 修法是把判据放进 <c>AuditValueBinder.Apply</c> —— 所有审计路径的唯一漏斗。
        /// </para>
        /// </summary>
        [Fact]
        public void 审计改写把值改长_参数通道也否决()
        {
            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new NativeChannelDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.Aop.AuditValue += delegate(object sender, AopAuditValueEventArgs e)
                {
                    if (e.Property != null && e.Property.Name == "Sn")
                    {
                        e.NewValue = "AUDITED-DATA-LONGER-THAN-8";
                    }
                };

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<LenProbe>()
                        .Values(new LenProbe { Id = 1, Sn = "OK" })   // 原值合法
                        .ToRendered();
                });

                Assert.Equal("Column.Length", ex.Feature);
                Assert.Contains("sn", ex.Message);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>审计改写把值改长 ⇒ 原生批量通道同样否决，且不进驱动</b>。
        /// <para>
        /// 与上一条是「同一不变式、两个通道」的成对用例：批量通道的守卫在
        /// <c>InsertBuilder.Values()</c>（构造期、原值），审计在 <c>BulkRows()</c> 里克隆后改值 ——
        /// 修前同样绕过。计数器证明「一次驱动调用都没发生」。
        /// </para>
        /// </summary>
        [Fact]
        public void 审计改写把值改长_原生批量通道同样否决且不碰驱动()
        {
            NativeChannelDialect dialect = new NativeChannelDialect();
            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.Aop.AuditValue += delegate(object sender, AopAuditValueEventArgs e)
                {
                    if (e.Property != null && e.Property.Name == "Sn")
                    {
                        e.NewValue = "AUDITED-DATA-LONGER-THAN-8";
                    }
                };

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<LenProbe>()
                        .Values(new[] { new LenProbe { Id = 1, Sn = "OK" } })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });
                });

                Assert.Equal("Column.Length", ex.Feature);
                Assert.Equal(0, dialect.BulkInsertCalls);
            }
        }

        /// <summary>
        /// <b>构造期之后改实体 ⇒ 原生通道仍要拦</b>（B10 第二轮复核；上一轮的判断错了）。
        /// <para>
        /// 上一轮我判「不成立」，理由是 <c>Values() → AppendRow → ParameterCollector.Add</c>
        /// 在构造期就过了守卫。那个结论只对<b>值快照</b>成立：守卫看的是建参数节点那一刻的值。
        /// 而原生通道交给驱动的是 <c>_entities</c> 里的<b>对象引用</b> ——
        /// 没有 AOP 时 <c>BulkRows()</c> 走 <c>ToObjectList()</c>，返回的就是调用方那个对象本身。
        /// 调用方在 <c>Values()</c> 之后改它（复用实体、循环里改同一实例、先挂链后填值），
        /// 驱动拿到的是<b>新值</b>、守卫看到的是<b>旧值</b> ⇒ 真库上静默截断落库，API 报成功。
        /// </para>
        /// <para>
        /// ★ 这正是姊妹守卫 <c>EmptyStringWriteGuard.RequireRows</c> 必须挂在这里的理由 ——
        /// 它判的也是 <c>_entities</c> 的<b>当前</b>状态，而不是参数节点里的快照。
        /// 我上一轮把长度守卫的第二个落点选在「审计漏斗」（<c>AuditValueBinder</c>），
        /// 那只能覆盖「审计改值」，覆盖不了「调用方改对象」—— 两个落点<b>不等价</b>。
        /// </para>
        /// </summary>
        [Fact]
        public void 构造期之后改实体_原生通道仍要否决()
        {
            NativeChannelDialect dialect = new NativeChannelDialect();
            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                LenProbe row = new LenProbe { Id = 1, Sn = "OK" };

                // 链已挂好（参数节点此刻是 "OK"，守卫已通过）。
                var insert = db.InsertInto<LenProbe>().Values(new[] { row });

                // ★ 构造期之后改同一个对象 —— 参数节点不会跟着变，但驱动读的是这个对象。
                row.Sn = "EXCEEDED-AFTER-VALUES";

                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    insert.ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });
                });

                Assert.Equal("Column.Length", ex.Feature);
                Assert.Contains("sn", ex.Message);

                // 一次驱动调用都不能发生（否则真库上已经截断落库了）。
                Assert.Equal(0, dialect.BulkInsertCalls);
            }
        }

        /// <summary>
        /// <b>异步版同一缺口</b>：<c>ExecuteBulkAsync</c> 是另一条独立实现
        /// （<c>ExecuteBulk</c> 的 asynchrony 不走同一个方法体），修一处不覆盖另一处 ——
        /// 这正是本仓库 P-01 的高频形状，故两条各写一条成对用例。
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task 构造期之后改实体_异步原生通道同样否决()
        {
            NativeChannelDialect dialect = new NativeChannelDialect();
            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                LenProbe row = new LenProbe { Id = 1, Sn = "OK" };
                var insert = db.InsertInto<LenProbe>().Values(new[] { row });
                row.Sn = "EXCEEDED-AFTER-VALUES";

                WaahDBL.NotSupportedException ex = await Assert.ThrowsAsync<WaahDBL.NotSupportedException>(
                    async delegate
                    {
                        await insert.ExecuteBulkAsync(
                            new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });
                    });

                Assert.Equal("Column.Length", ex.Feature);
                Assert.Equal(0, dialect.BulkInsertCalls);
            }
        }
        /// <summary>
        /// <b>单行插入：构造期否决</b>（只走参数化通道，<b>不</b>经批量入口）。
        /// <para>
        /// <b>为什么单独一条</b>：上一轮给批量入口加了 <c>ColumnLengthGuard.RequireRows</c> 之后，
        /// <c>批量插入_超长SN_构造期否决_且不碰驱动通道</c> 的咬合力被<b>转移</b>到了新守卫上 ——
        /// 把参数收集器那道删掉，它仍然是绿的（实测：删掉后整组只有 3 条红，不含它）。
        /// 也就是说那条用例名里的「构造期」不再被单独证明。这条补上这个空缺：
        /// 它只调 <c>.Values(...)</c>，而 <c>Values</c> 本身就要建参数节点 ⇒ 删掉参数收集器的守卫它必红。
        /// </para>
        /// <para>
        /// ★ 这正是 P-07 的第二种形态：**加第二道守卫会让原用例失去咬合力**，而用例名还停在旧语义上。
        /// </para>
        /// </summary>
        [Fact]
        public void 单行插入_超长SN_构造期否决()
        {
            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new NativeChannelDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // `.Values(...)` 这一步就要抛 —— 连 Execute 都不用调。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<LenProbe>()
                        .Values(new LenProbe { Id = 1, Sn = "SN000001-TOO-LONG" });
                });

                Assert.Equal("Column.Length", ex.Feature);
                Assert.Contains("sn", ex.Message);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>Update 的 L2 分块通道</b>（不走 staging）：超长值同样否决。
        /// <para>
        /// 与上面的 L3 用例是「同一条不变式、两条通道」的成对版本。L2 的值来自
        /// <c>BuildAuditedCellValues</c>（审计后的二维数组），再经 <c>parameters.Add(value, column)</c>
        /// 建节点 —— 守卫就在参数收集器里，所以判的是<b>审计后</b>的值，不是原值。
        /// </para>
        /// <para>
        /// 这条此前没有用例：L3 那条用了 <c>.BulkThreshold(1)</c> 强制走 staging，
        /// 而 L2 是默认路径 —— 「只测了非默认那条」正好是 P-07 的形状。
        /// </para>
        /// </summary>
        [Fact]
        public void 批量更新_L2分块_超长值同样否决()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new L3TestBulkDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Update<LenProbe>()
                        .Set(x => x.Sn)
                        .BulkThreshold(int.MaxValue)   // 阈值拉到顶 ⇒ 强制走 L2 分块
                        .Values(new List<LenProbe>
                        {
                            new LenProbe { Id = 1, Sn = "SN000001-TOO-LONG" }
                        })
                        .Execute();
                });

                Assert.Equal("Column.Length", ex.Feature);
                Assert.Contains("sn", ex.Message);

                // 渲染期就否决 ⇒ 一条 SQL 都没发。
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>Upsert 的单条 MERGE 通道</b>：超长值否决。
        /// <para>
        /// 值经 <c>BuildChunkNode → parameters.Add(value, column)</c>，守卫在参数收集器里。
        /// 这条与「UseTempDB 通道」是两条路（一个建参数节点、一个不建），要各有一条用例。
        /// </para>
        /// </summary>
        [Fact]
        public void Upsert单条MERGE_超长值否决()
        {
            UpsertBulkTestDialect dialect = new UpsertBulkTestDialect();
            dialect.Capabilities.SupportsUpsert = true;
            dialect.Capabilities.SupportsUpsertSkipUnchanged = false;

            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Upsert<LenProbe>()
                        .Values(new LenProbe { Id = 1, Sn = "SN000001-TOO-LONG" })
                        .Execute();
                });

                Assert.Equal("Column.Length", ex.Feature);
                Assert.Contains("sn", ex.Message);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>Upsert 的分块 MERGE 通道</b>（多行）：超长值否决。
        /// <para>
        /// 与单条那条的区别是「每块一个独立 ParameterCollector」—— 分块边界可能让
        /// 某个超长值落在第 2 块，只在第 1 块挂守卫的写法会漏。这条用例用 3 行、其中第 3 行超长。
        /// </para>
        /// </summary>
        [Fact]
        public void Upsert分块MERGE_第三行超长也否决()
        {
            UpsertBulkTestDialect dialect = new UpsertBulkTestDialect();
            dialect.Capabilities.SupportsUpsert = true;
            dialect.Capabilities.SupportsUpsertSkipUnchanged = false;

            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Upsert<LenProbe>()
                        .Values(new List<LenProbe>
                        {
                            new LenProbe { Id = 1, Sn = "SN000001" },
                            new LenProbe { Id = 2, Sn = "SN000002" },
                            new LenProbe { Id = 3, Sn = "SN000003-TOO-LONG" }
                        })
                        .Execute();
                });

                Assert.Equal("Column.Length", ex.Feature);
                Assert.Contains("sn", ex.Message);
                Assert.Empty(connection.SqlLog);
            }
        }
        /// <summary>
        /// <b>Upsert 的非 staging 通道缺空串守卫</b>（本轮扫出的真缺口，与长度守卫同族）。
        /// <para>
        /// <c>EmptyStringWriteGuard.RequireValue</c> 挂在 <c>InsertBuilder.AppendRow</c> 的循环里，
        /// 而 <c>UpsertBuilder</c> 有<b>自己的</b>取值循环（<c>BuildChunkNode</c>）—— 它只调
        /// <c>parameters.Add(value, column)</c>，而参数收集器里只有<b>长度</b>守卫，没有空串守卫。
        /// 于是在「Oracle 语义」（<c>SupportsEmptyString = false</c>）的方言上：
        /// <c>Insert</c> 写 <c>""</c> 构建期抛，<c>Upsert</c> 写 <c>""</c> 静默变 NULL。
        /// </para>
        /// <para>
        /// ★ 这又是 P-01：空串这条不变式有三个落点（单行 Insert / 批量入口 / L3 staging），
        /// Upsert 的两条 MERGE 通道一条都没挂 —— 而且 <c>Values</c> 的取值循环与 Insert 的
        /// 看起来"几乎一样"，所以没人会觉得它缺。
        /// </para>
        /// </summary>
        [Fact]
        public void Upsert单条MERGE_空串在Oracle类方言上否决()
        {
            UpsertBulkTestDialect dialect = new UpsertBulkTestDialect();
            dialect.Capabilities.SupportsUpsert = true;
            dialect.Capabilities.SupportsUpsertSkipUnchanged = false;
            dialect.Capabilities.SupportsEmptyString = false;   // Oracle 语义：'' 即 NULL

            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Upsert<LenProbe>()
                        .Values(new LenProbe { Id = 1, Sn = string.Empty })
                        .Execute();
                });

                Assert.Equal("空字符串写入", ex.Feature);
                Assert.Contains("sn", ex.Message);
                Assert.Empty(connection.SqlLog);
            }
        }

        /// <summary>
        /// <b>Upsert 分块 MERGE 同样缺</b>：多行里第 2 行是空串。
        /// <para>
        /// 与单条那条成对：分块路径有自己的循环与收集器，只在一处挂守卫会漏掉另一处。
        /// </para>
        /// </summary>
        [Fact]
        public void Upsert分块MERGE_第二行空串也否决()
        {
            UpsertBulkTestDialect dialect = new UpsertBulkTestDialect();
            dialect.Capabilities.SupportsUpsert = true;
            dialect.Capabilities.SupportsUpsertSkipUnchanged = false;
            dialect.Capabilities.SupportsEmptyString = false;

            FakeConnection connection = new FakeConnection();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Upsert<LenProbe>()
                        .Values(new List<LenProbe>
                        {
                            new LenProbe { Id = 1, Sn = "SN000001" },
                            new LenProbe { Id = 2, Sn = string.Empty }
                        })
                        .Execute();
                });

                Assert.Equal("空字符串写入", ex.Feature);
                Assert.Empty(connection.SqlLog);
            }
        }
    }
}
