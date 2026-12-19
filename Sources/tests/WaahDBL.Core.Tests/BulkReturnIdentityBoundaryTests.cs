using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>BulkConfig.ReturnIdentity</c> 的边界与入口覆盖</b>（D356）。
    /// <para>
    /// 之前只有「五家方言端到端」用例（真库跑通了就结束），而<b>边界与入口</b>是空的：
    /// </para>
    /// <list type="bullet">
    /// <item><b>3 个构建期守卫无用例</b>：无自增列 / 两个自增列 / <c>byte[]</c> 转换器 ——
    /// 守卫存在但没人咬住，改坏了不会红（本库反复吃过的亏）。</item>
    /// <item><b>2 个入口漏了分支</b>：<c>ExecuteBulkAsync</c> 与 <c>ExecuteBulkInTransaction</c>
    /// 此前<b>根本不处理</b> <c>ReturnIdentity</c> —— 异步调用会静默返回
    /// <c>IdentitySource.None</c> / <c>Identities = null</c>，而调用方以为拿到了 Id。
    /// 这正是 P-01「多出口只修一处」的形状（与 B54/B55 同源）。</item>
    /// </list>
    /// <para>
    /// ★ 用什么替身：<see cref="IdentityTestDialect"/> 不执行任何 SQL，只返回一串 Id ——
    /// 目的是把「入口是否走到回写分支」与「SQL 长什么样」<b>解耦</b>。
    /// SQL 正确性由五家真库用例负责，这里只负责<b>控制流</b>。
    /// </para>
    /// </summary>
    public class BulkReturnIdentityBoundaryTests
    {
        // ─────────────────────────── 实体 ───────────────────────────

        [Table("t_id_probe")]
        public class IdProbe
        {
            [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            [Column(Name = "sn")]
            public string Sn { get; set; }
        }

        /// <summary>主键<b>不是</b>自增列（如 Guid / 业务主键）。</summary>
        [Table("t_no_id")]
        public class NoIdentityProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "sn")]
            public string Sn { get; set; }
        }

        /// <summary>
        /// 两个自增列（复合主键形态）：<c>IdentityColumns.Count == 2</c>。
        /// <para>
        /// ★ 必须额外带一个<b>普通列</b>：批量插入的列是「自动推断的非自增列」，
        /// 若全是自增列，会在更早的「无可插入列」处就抛，走不到本用例要验证的那道守卫。
        /// </para>
        /// </summary>
        [Table("t_two_id")]
        public class TwoIdentityProbe
        {
            [Column(Name = "a", IsPrimary = true, IsIdentity = true)]
            public int A { get; set; }

            [Column(Name = "b", IsPrimary = true, IsIdentity = true)]
            public int B { get; set; }

            [Column(Name = "sn")]
            public string Sn { get; set; }
        }

        /// <summary>明文 → 字节：<c>ProviderType == byte[]</c>，仍是唯一被拒的载体。</summary>
        [Table("t_byte_probe")]
        public class ByteConverterProbe
        {
            [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            [Column(Name = "payload")]
            [ValueConverter(typeof(PayloadConverter))]
            public string Payload { get; set; }
        }

        public sealed class PayloadConverter : ValueConverter<string, byte[]>
        {
            public PayloadConverter()
                : base(v => System.Text.Encoding.UTF8.GetBytes(v),
                       v => System.Text.Encoding.UTF8.GetString(v))
            {
            }
        }

        // ─────────────────────────── 替身方言 ───────────────────────────

        /// <summary>
        /// 会「返回 Id」的替身：<b>不发任何 SQL</b>，只把 <c>firstId</c> 起的一串 Id 交回去。
        /// <para>
        /// 之所以能做到：<c>IBulkInsertIdentityDialect</c> 的约定是「插入与取 Id 同一条语句」，
        /// 而本类把「那一条语句」整个替换成了一段假逻辑 —— 上层拿到的形状与真跑一致。
        /// </para>
        /// </summary>
        private sealed class IdentityTestDialect : TestDialect, IBulkInsertIdentityDialect
        {
            private readonly long _firstId;
            private readonly BulkPath _pathUsed;

            /// <summary>被调用次数 —— 用来证明「守卫抛之前<b>没有</b>进到写库」。</summary>
            public int Calls;

            public IdentityTestDialect(
                long firstId = 1000,
                BulkPath pathUsed = BulkPath.MultiRowValues,
                bool supportsTransactionalBulk = false)
                : base(true)
            {
                _firstId = firstId;
                _pathUsed = pathUsed;
                Capabilities.SupportsTransactionalBulk = supportsTransactionalBulk;
            }

            public IdentitySource IdentitySource
            {
                get { return IdentitySource.Native; }
            }

            public BulkPath PathUsed
            {
                get { return _pathUsed; }
            }

            public IReadOnlyList<long> BulkInsertReturningIdentity(
                DbConnection connection,
                DbTransaction transaction,
                string schema,
                string tableName,
                IList<ColumnInfo> columns,
                IList<object> entities,
                ColumnInfo identityColumn)
            {
                Calls++;

                List<long> ids = new List<long>(entities.Count);
                for (int i = 0; i < entities.Count; i++)
                {
                    ids.Add(_firstId + i);
                }

                return ids;
            }
        }

        private static WaahDBLContext CreateContext(TestDialect dialect, FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static List<IdProbe> Rows(int count)
        {
            List<IdProbe> rows = new List<IdProbe>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new IdProbe { Sn = "row-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            }

            return rows;
        }

        // ─────────────────────── 守卫 1：无自增列 ───────────────────────

        /// <summary>
        /// 没有自增列 ⇒ <b>写库之前</b>抛，且报文说出「自增列数为 0」。
        /// <para>
        /// 为什么要断言 <c>Calls == 0</c>：只断言「抛了」不够 —— 若守卫在写库之后才抛，
        /// 数据已经进去了，用户拿不到 Id 又回不了头。
        /// </para>
        /// </summary>
        [Fact]
        public void 无自增主键_写库前否决()
        {
            IdentityTestDialect dialect = new IdentityTestDialect();
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.InsertInto<NoIdentityProbe>()
                        .Values(new[] { new NoIdentityProbe { Id = 1, Sn = "a" } })
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });
                });

                Assert.Contains("自增列数为 0", ex.Message);
                Assert.Contains("恰好一个", ex.Message);

                // ★ 守卫在写库之前 ⇒ 回写通道一次都没被调用、一条 SQL 都没发。
                Assert.Equal(0, dialect.Calls);
                Assert.Empty(connection.SqlLog);
            }
        }

        // ─────────────────────── 守卫 2：两个自增列 ───────────────────────

        /// <summary>
        /// 两个自增列（复合主键形态）⇒ 抛，报文说的数必须是 <c>2</c>。
        /// <para>
        /// ★ 与上一条<b>故意分开</b>：同一个守卫的 <c>count</c> 分支不同。
        /// 若有人把判据写成 <c>Count == 0</c>，只测上一条是绿的（P-07「补第二道守卫后删掉第一道」的反向）。
        /// </para>
        /// </summary>
        [Fact]
        public void 两个自增列_写库前否决()
        {
            IdentityTestDialect dialect = new IdentityTestDialect();
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.InsertInto<TwoIdentityProbe>()
                        .Values(new[] { new TwoIdentityProbe { A = 1, B = 2, Sn = "x" } })
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });
                });

                Assert.Contains("自增列数为 2", ex.Message);
                Assert.Contains("复合主键", ex.Message);

                Assert.Equal(0, dialect.Calls);
                Assert.Empty(connection.SqlLog);
            }
        }

        // ─────────────────── 守卫 3：byte[] 转换器 ───────────────────

        /// <summary>
        /// <c>string → byte[]</c> 的转换器列 + <c>ReturnIdentity</c> ⇒ <b>不再否决</b>（D358）。
        /// <para>
        /// D350～D357 这里断言的是「写库前抛」：二进制载体的驱动绑定当时没做真库验证，否决是保守选择。
        /// D358 起五家都逐字节验证过（原生通道 / 回写 Id / staging 灌数三条各一遍），
        /// 否决只剩误伤 —— 改成「走到回写分支并把 Id 交回去」。
        /// </para>
        /// </summary>
        [Fact]
        public void byte数组转换器_不再否决()
        {
            IdentityTestDialect dialect = new IdentityTestDialect();
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                BulkResult result = db.InsertInto<ByteConverterProbe>()
                    .Values(new[] { new ByteConverterProbe { Payload = "secret" } })
                    .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                Assert.Equal(1, dialect.Calls);
                Assert.Single(result.Identities);
            }
        }

        // ──────────────── 守卫 4：方言不支持回写 ────────────────

        /// <summary>
        /// 方言<b>没实现</b> <see cref="IBulkInsertIdentityDialect"/> ⇒ 抛，并给出可执行出路。
        /// <para>
        /// 断言报文里必须有「<c>.Output(...)</c>」—— 这是用户当下真能用的替代方案；
        /// 只说「不支持」而不给出路，等于让用户自己去翻源码。
        /// </para>
        /// </summary>
        [Fact]
        public void 方言不支持回写_抛出且给出路()
        {
            FakeConnection connection = new FakeConnection();

            // 注意：这里是**裸 TestDialect**（没实现 IBulkInsertIdentityDialect）。
            using (WaahDBLContext db = CreateContext(new TestDialect(true), connection))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.InsertInto<IdProbe>()
                        .Values(Rows(1))
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });
                });

                Assert.Contains("不支持在批量插入时回写自增 Id", ex.Message);
                Assert.Contains(".Output(", ex.Message);
                Assert.Empty(connection.SqlLog);
            }
        }

        // ──────────────── 守卫 5：空实体列表 ────────────────

        /// <summary>
        /// 空列表 ⇒ 在入口就被拒（不是走到回写通道再发现「返回 0 个 Id」）。
        /// </summary>
        [Fact]
        public void 空实体列表_入口否决()
        {
            IdentityTestDialect dialect = new IdentityTestDialect();
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<IdProbe>()
                        .Values(new List<IdProbe>())
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });
                });

                Assert.Contains("至少一行", ex.Message);
                Assert.Equal(0, dialect.Calls);
            }
        }

        // ──────────────── 入口 1：同步 ────────────────

        /// <summary>
        /// 同步入口的基线：Id 按位置回填、<c>Identities</c> 与实体逐位相同、
        /// <c>IdentitySource</c> 来自方言。
        /// </summary>
        [Fact]
        public void 同步入口_按位置回写()
        {
            IdentityTestDialect dialect = new IdentityTestDialect(5000);
            FakeConnection connection = new FakeConnection();
            List<IdProbe> rows = Rows(3);

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                BulkResult result = db.InsertInto<IdProbe>()
                    .Values(rows)
                    .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                Assert.Equal(1, dialect.Calls);
                Assert.Equal(3, result.AffectedRows);
                Assert.Equal(IdentitySource.Native, result.IdentitySource);
                Assert.NotNull(result.Identities);
                Assert.Equal(3, result.Identities.Count);

                for (int i = 0; i < rows.Count; i++)
                {
                    Assert.Equal(5000 + i, result.Identities[i]);
                    Assert.Equal((int)(5000 + i), rows[i].Id);
                }
            }
        }

        /// <summary>
        /// <b><c>ReturnIdentity</c> 必须优先于 <c>ForceMultiRow</c></b>。
        /// <para>
        /// 两者都走多行 VALUES，但只有前者带返回子句。此前分支顺序写错过一次
        /// （<c>ForceMultiRow</c> 在前 ⇒ 静默丢 Id），这里钉住顺序。
        /// </para>
        /// </summary>
        [Fact]
        public void ReturnIdentity优先于ForceMultiRow()
        {
            IdentityTestDialect dialect = new IdentityTestDialect(7000);
            FakeConnection connection = new FakeConnection();
            List<IdProbe> rows = Rows(2);

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                BulkResult result = db.InsertInto<IdProbe>()
                    .Values(rows)
                    .ExecuteBulk(new BulkConfig
                    {
                        Strategy = BulkStrategy.ForceMultiRow,
                        ReturnIdentity = true
                    });

                // 走了回写通道（而不是被 ForceMultiRow 短路掉）。
                Assert.Equal(1, dialect.Calls);
                Assert.Equal(IdentitySource.Native, result.IdentitySource);
                Assert.Equal(2, result.Identities.Count);
                Assert.Equal(7000, rows[0].Id);
                Assert.Equal(7001, rows[1].Id);
            }
        }

        // ──────────────── 入口 2：PathUsed 来自方言 ────────────────

        /// <summary>
        /// <c>PathUsed</c> 必须<b>取方言的声明</b>，不能在上层写死 <c>MultiRowValues</c>。
        /// <para>
        /// 为什么值得一条用例：SQL Server 是「<c>SqlBulkCopy</c> 灌 staging + <c>MERGE</c>」，
        /// 写死会让调用方以为走的是参数化多行 INSERT，<b>据此判断吞吐就会误判</b>。
        /// </para>
        /// </summary>
        [Fact]
        public void PathUsed取自方言声明()
        {
            IdentityTestDialect dialect = new IdentityTestDialect(1, BulkPath.StagingMerge);
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                BulkResult result = db.InsertInto<IdProbe>()
                    .Values(Rows(1))
                    .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                Assert.Equal(BulkPath.StagingMerge, result.PathUsed);
            }
        }

        // ──────────────── 入口 3：异步 ────────────────

        /// <summary>
        /// <b>异步入口也必须回写 Id</b>（D356 补的缺口）。
        /// <para>
        /// 此前 <c>ExecuteBulkCoreAsync</c> 里<b>没有</b> <c>ReturnIdentity</c> 分支：
        /// 异步调用会一路走原生通道 / 多行 VALUES，返回
        /// <c>IdentitySource.None</c> + <c>Identities = null</c> + 实体 Id 仍是 0，
        /// 而<b>不会抛任何异常</b>。这是本库最危险的一类缺陷（静默失效）。
        /// </para>
        /// </summary>
        [Fact]
        public async Task 异步入口_也回写Id()
        {
            IdentityTestDialect dialect = new IdentityTestDialect(9000);
            FakeConnection connection = new FakeConnection();
            List<IdProbe> rows = Rows(2);

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                BulkResult result = await db.InsertInto<IdProbe>()
                    .Values(rows)
                    .ExecuteBulkAsync(new BulkConfig { ReturnIdentity = true });

                Assert.Equal(1, dialect.Calls);
                Assert.Equal(IdentitySource.Native, result.IdentitySource);
                Assert.Equal(2, result.Identities.Count);
                Assert.Equal(9000, rows[0].Id);
                Assert.Equal(9001, rows[1].Id);
            }
        }

        /// <summary>
        /// 异步入口：<b>已取消的令牌</b>必须在写库之前挡住（一条 SQL 都不发）。
        /// <para>
        /// 这条钉的是「同步执行也要先查取消」—— 回写路径在本库里是同步实现的
        /// （各家 <c>RETURNING</c> / <c>OUTPUT</c> 都建立在同步 ADO 上），
        /// 若忘了前置检查，取消就形同虚设。
        /// </para>
        /// </summary>
        [Fact]
        public async Task 异步入口_已取消_写库前挡住()
        {
            IdentityTestDialect dialect = new IdentityTestDialect(1);
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                CancellationToken cancelled = new CancellationToken(true);

                await Assert.ThrowsAnyAsync<OperationCanceledException>(delegate
                {
                    return db.InsertInto<IdProbe>()
                        .Values(Rows(2))
                        .ExecuteBulkAsync(new BulkConfig { ReturnIdentity = true }, cancelled);
                });

                Assert.Equal(0, dialect.Calls);
                Assert.Empty(connection.SqlLog);
            }
        }

        // ──────────────── 入口 4：事务版 ────────────────

        /// <summary>
        /// <b><c>ExecuteBulkInTransaction</c> 也必须回写 Id</b>（D356 补的缺口）。
        /// <para>
        /// 此前它按「<c>SupportsTransactionalBulk</c>」二选一：false 的方言（MySQL / SQLite）
        /// 落到 <c>ExecuteBulkViaValuesCore</c> —— 那条<b>不带返回子句</b>，
        /// 于是 <c>ReturnIdentity</c> 被<b>静默忽略</b>；即使走了 native 分支，
        /// 返回的 <c>BulkResult</c> 也没把 <c>IdentitySource</c> / <c>Identities</c> 透传出去。
        /// </para>
        /// <para>
        /// 替身默认 <c>SupportsTransactionalBulk == false</c>，正好是「会被静默忽略」的那一档。
        /// </para>
        /// </summary>
        [Fact]
        public void 事务入口_非事务方言_也回写Id()
        {
            IdentityTestDialect dialect = new IdentityTestDialect(11000, BulkPath.MultiRowValues, false);
            FakeConnection connection = new FakeConnection();
            List<IdProbe> rows = Rows(2);

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                BulkResult result = db.InsertInto<IdProbe>()
                    .Values(rows)
                    .ExecuteBulkInTransaction(new BulkConfig { ReturnIdentity = true });

                Assert.Equal(1, dialect.Calls);
                Assert.Equal(IdentitySource.Native, result.IdentitySource);
                Assert.Equal(2, result.Identities.Count);
                Assert.Equal(11000, rows[0].Id);
                Assert.Equal(11001, rows[1].Id);
            }
        }

        /// <summary>
        /// 事务入口的另一档：<c>SupportsTransactionalBulk == true</c> 时也必须回写。
        /// <para>
        /// ★ 与上一条<b>成对</b>（P-15 的双向写法）：只测 false 那一档，
        /// 「有人把 ReturnIdentity 塞进 native 分支里」这种改法在 true 档仍会绿，缺陷会漏过去。
        /// </para>
        /// <para>
        /// ★ 顺带记一个被变异验证揭出来的事实：本方法原先在 native 分支里还有两行
        /// <c>identitySource = native.IdentitySource; identities = native.Identities;</c>，
        /// 但 <c>ReturnIdentity</c> 在分支<b>之前</b>就 return 了 ⇒ 那两行<b>永远执行不到</b>，
        /// 变异后 12 条用例<b>一条都不红</b>。它们是死代码，已改成提前返回并删掉
        /// （同一份结论不写两处 —— 那正是 P-01 的温床）。
        /// </para>
        /// </summary>
        [Fact]
        public void 事务入口_事务方言_也回写Id()
        {
            IdentityTestDialect dialect = new IdentityTestDialect(21000, BulkPath.MultiRowValues, true);
            FakeConnection connection = new FakeConnection();
            List<IdProbe> rows = Rows(2);

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                BulkResult result = db.InsertInto<IdProbe>()
                    .Values(rows)
                    .ExecuteBulkInTransaction(new BulkConfig { ReturnIdentity = true });

                Assert.Equal(1, dialect.Calls);
                Assert.Equal(IdentitySource.Native, result.IdentitySource);
                Assert.Equal(2, result.Identities.Count);
                Assert.Equal(21000, rows[0].Id);
                Assert.Equal(21001, rows[1].Id);
            }
        }
    }
}
