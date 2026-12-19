using System;
using System.Data;
using System.Linq;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>参数的「声明 CLR 类型」</b>（D183）。
    /// <para>
    /// <b>为什么需要它</b>：<c>ParameterSpec</c> 原先只有 <c>DbType</c>，而 <c>DbType</c> 有两个天然盲区：
    /// </para>
    /// <list type="number">
    /// <item><b>空值没有值类型可看</b> —— <c>TimeSpan</c> 的中立声明是 <c>DbType.Int64</c>（ticks 形态），
    /// 可它在 PG 上是 <c>interval</c>、在 Oracle 是 <c>INTERVAL DAY TO SECOND</c>、在 MySQL 是 <c>time</c>。
    /// 非空值可以靠「值 + 方言钩子」纠正，<b>NULL 只能靠声明类型</b> —— 而 <c>DbType.Int64</c>
    /// 同时也是 <c>long</c> 的声明，仅凭它区分不了「这是一个时长」还是「这是一个整数」。</item>
    /// <item><b>用户写下的类型比值更准</b> —— <c>Sql.Param&lt;TimeSpan?&gt;("span", null)</c> 明确说了
    /// 「这是可空时长」，框架不该去猜。</item>
    /// </list>
    /// </summary>
    public class ParameterDeclaredTypeTests
    {
        private static WaahDBLContext CreateContext(
            TimeSpanStorage timeSpanStorage = TimeSpanStorage.Ticks,
            DateTimeOffsetStorage dateTimeOffsetStorage = DateTimeOffsetStorage.Native,
            DateOnlyStorage dateOnlyStorage = DateOnlyStorage.Native,
            TimeOnlyStorage timeOnlyStorage = TimeOnlyStorage.Native)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(
                true, 30, false, true, true, SetOperationGroupingModel.IntersectTighter, true,
                dateOnlyStorage, timeOnlyStorage, timeSpanStorage, dateTimeOffsetStorage);

            return new WaahDBLContext(options);
        }

        private static void Resolve(
            WaahDBLContext db, DbType? declared, Type clrType, object value,
            out DbType? dbType, out object bound)
        {
            ParameterBinder.Resolve(db.Dialect, declared, clrType, value, out dbType, out bound);
        }

        // ───────────────────── ① 声明类型从哪来 ─────────────────────

        /// <summary>
        /// <b><c>Sql.Param&lt;T&gt;</c> 记录泛型实参</b>：<c>Param&lt;long&gt;</c> 的参数，
        /// 即便值是装箱的 <c>long</c>，声明类型也是 <c>long</c>。
        /// </summary>
        [Fact]
        public void Sql_Param泛型_记录声明类型()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("[qty] > @n", Sql.Param<long>("n", 5L)))
                    .Select(x => new { x.Id })
                    .ToRendered();

                Assert.Single(rendered.Parameters);
                Assert.Equal(typeof(long), rendered.Parameters[0].ClrType);
            }
        }

        /// <summary>
        /// <b>可空泛型实参原样保留</b>：<c>Param&lt;TimeSpan?&gt;("span", null)</c> 的声明类型是
        /// <c>TimeSpan?</c>（不是剥皮后的 <c>TimeSpan</c>）—— 「可空」这件事由声明者说了算。
        /// </summary>
        [Fact]
        public void Sql_Param泛型_可空类型原样保留()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("[qty] > @n", Sql.Param<TimeSpan?>("n", null)))
                    .Select(x => new { x.Id })
                    .ToRendered();

                Assert.Equal(typeof(TimeSpan?), rendered.Parameters[0].ClrType);
                Assert.Null(rendered.Parameters[0].Value);
            }
        }

        /// <summary>
        /// <b>显式声明 Size 不能把声明类型弄丢</b>（P39）。
        /// <para>
        /// <b>缺陷形态</b>：<c>AddRaw</c> 在「用户显式声明了 DbType/Size/Precision/Scale」时
        /// <b>重建</b>参数节点，重建时漏了第 7 参（声明 CLR 类型）⇒ 声明类型变 null。
        /// 触发条件：<c>Sql.Param&lt;T&gt;</c> 只声明 <c>Size</c>（不声明 DbType）+ 值为 <c>null</c> +
        /// PostgreSQL —— 于是这条语句以「无类型参数」出库，PG 直接 <c>42P08</c>
        /// （<c>could not determine data type of parameter</c>）。
        /// </para>
        /// <para>
        /// 这条断言的是「重建后的节点仍带着声明类型」；参数值为 null，所以类型只可能来自声明。
        /// </para>
        /// </summary>
        [Fact]
        public void Sql_Param泛型_显式声明Size后_声明类型不丢()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("[lot_no] = @n", Sql.Param<string>("n", null, null, 50, null, null)))
                    .Select(x => new { x.Id })
                    .ToRendered();

                Assert.Single(rendered.Parameters);
                Assert.Equal(typeof(string), rendered.Parameters[0].ClrType);
                Assert.Equal(50, rendered.Parameters[0].Size);
            }
        }

        /// <summary>显式声明 <c>DbType</c> 走的是同一个重建分支，声明类型同样不能丢。</summary>
        [Fact]
        public void Sql_Param泛型_显式声明DbType后_声明类型不丢()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("[lot_no] = @n",
                        Sql.Param<string>("n", null, DbType.AnsiString, 50, null, null)))
                    .Select(x => new { x.Id })
                    .ToRendered();

                Assert.Equal(typeof(string), rendered.Parameters[0].ClrType);
                Assert.Equal(DbType.AnsiString, rendered.Parameters[0].DbType);
            }
        }

        /// <summary>显式声明精度/标度（decimal）同样要保住声明类型。</summary>
        [Fact]
        public void Sql_Param泛型_显式声明精度后_声明类型不丢()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("[qty] = @n", Sql.Param<decimal?>("n", null, null, null, 18, 6)))
                    .Select(x => new { x.Id })
                    .ToRendered();

                Assert.Equal(typeof(decimal?), rendered.Parameters[0].ClrType);
                Assert.Equal((byte)18, rendered.Parameters[0].Precision);
                Assert.Equal((byte)6, rendered.Parameters[0].Scale);
            }
        }

        /// <summary>
        /// <b>列参数的声明类型取自列的 CLR 类型</b>：<c>Where(x =&gt; x.Qty &gt; 1m)</c> 的参数
        /// 是 <c>decimal</c>（列类型），不是「值恰好是 decimal」。
        /// </summary>
        [Fact]
        public void 列参数_带列的CLR类型()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => x.Qty > 1m)
                    .Select(x => new { x.Id })
                    .ToRendered();

                Assert.Single(rendered.Parameters);
                Assert.Equal(typeof(decimal), rendered.Parameters[0].ClrType);
            }
        }

        // ───────────────────── ② 空值：按载体声明（本次修复的核心） ─────────────────────

        /// <summary>
        /// <b>ticks 载体的方言</b>（SQL Server / SQLite）：空时长声明 <c>DbType.Int64</c>。
        /// </summary>
        [Fact]
        public void 空时长_ticks载体_声明Int64()
        {
            using (WaahDBLContext db = CreateContext(TimeSpanStorage.Ticks))
            {
                object bound;
                DbType? dbType;

                Resolve(db, DbType.Int64, typeof(TimeSpan?), null, out dbType, out bound);

                Assert.Equal(DbType.Int64, dbType);
                Assert.Same(DBNull.Value, bound);
            }
        }

        /// <summary>
        /// <b>interval 载体的方言</b>（PG / Oracle）：空时长<b>不声明 <c>DbType</c></b>
        /// （<c>DbType</c> 里没有「间隔」项）—— 这样驱动才会按目标列推断，或由 provider 的
        /// <c>IParameterValueTypeDialect</c> 补 <c>IntervalDS</c>。
        /// <para>
        /// 修复前这里给的是 <c>DbType.Int64</c>（ticks 形态的中立声明），实跑结果是 PG
        /// <c>42804: 字段 "dur" 的类型为 interval，但表达式的类型为 bigint</c>、
        /// Oracle <c>ORA-01790</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 空时长_interval载体_不声明DbType()
        {
            using (WaahDBLContext db = CreateContext(TimeSpanStorage.Interval))
            {
                object bound;
                DbType? dbType;

                Resolve(db, DbType.Int64, typeof(TimeSpan?), null, out dbType, out bound);

                Assert.Null(dbType);
                Assert.Same(DBNull.Value, bound);
            }
        }

        /// <summary><b>ClockTime 载体</b>（MySQL 的 <c>time</c>）：空时长声明 <c>DbType.Time</c>。</summary>
        [Fact]
        public void 空时长_clockTime载体_声明Time()
        {
            using (WaahDBLContext db = CreateContext(TimeSpanStorage.ClockTime))
            {
                object bound;
                DbType? dbType;

                Resolve(db, DbType.Int64, typeof(TimeSpan?), null, out dbType, out bound);

                Assert.Equal(DbType.Time, dbType);
                Assert.Same(DBNull.Value, bound);
            }
        }

        /// <summary>
        /// <b>普通 <c>long?</c> 的 NULL 不能被误伤</b>：它照旧声明 <c>DbType.Int64</c>。
        /// <para>
        /// 这条正是「为什么必须让 <c>ParameterSpec</c> 带上 CLR 类型」的证明 ——
        /// 仅凭 <c>DbType.Int64</c> 无法区分「时长」与「整数」，一刀切放宽会把所有 <c>long?</c> 变成无类型。
        /// </para>
        /// </summary>
        [Fact]
        public void 空long_仍声明Int64()
        {
            using (WaahDBLContext db = CreateContext(TimeSpanStorage.Interval))
            {
                object bound;
                DbType? dbType;

                Resolve(db, DbType.Int64, typeof(long?), null, out dbType, out bound);

                Assert.Equal(DbType.Int64, dbType);
            }
        }

        /// <summary>
        /// <b>空 <c>DateTimeOffset</c> 按方言载体</b>：MySQL 没有带时区类型（约定存 UTC 墙上时间），
        /// 非空值声明的是 <c>DbType.DateTime</c> —— NULL 也必须一致，否则
        /// 「有值能插、NULL 插不进」（或反过来）这种瘸腿行为就出来了。
        /// </summary>
        [Fact]
        public void 空DateTimeOffset_按载体声明()
        {
            object bound;
            DbType? dbType;

            using (WaahDBLContext db = CreateContext(dateTimeOffsetStorage: DateTimeOffsetStorage.UtcWallClock))
            {
                Resolve(db, DbType.DateTimeOffset, typeof(DateTimeOffset?), null, out dbType, out bound);

                Assert.Equal(DbType.DateTime, dbType);
            }

            using (WaahDBLContext db = CreateContext(dateTimeOffsetStorage: DateTimeOffsetStorage.Native))
            {
                Resolve(db, DbType.DateTimeOffset, typeof(DateTimeOffset?), null, out dbType, out bound);

                Assert.Equal(DbType.DateTimeOffset, dbType);
            }
        }

        /// <summary>
        /// <b>裸 SQL（<c>db.Ado</c>）路径同样按声明 CLR 类型定型</b>：这条路会克隆一次
        /// <see cref="ParameterSpec"/>（补方言前缀），克隆时若丢掉 <c>ClrType</c>，
        /// 空值时长的形态判定就又回到「按 <c>Int64</c> 猜」。
        /// <para>
        /// 断言只看最终 <c>DbParameter.DbType</c>：interval 载体下<b>不该</b>是 <c>Int64</c>
        /// （实际是「未声明」），而 <c>long?</c> 的 NULL 仍必须是 <c>Int64</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void Ado路径_保留声明类型()
        {
            // Ado 建命令要真连一次（它要创建 DbCommand），用与 AdoHelperTests 同一个假连接。
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(
                true, 30, false, true, true, SetOperationGroupingModel.IntersectTighter, true,
                DateOnlyStorage.Native, TimeOnlyStorage.Native, TimeSpanStorage.Interval);
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                using (System.Data.Common.DbCommand command = db.Ado.CreateCommand(
                    "SELECT 1 WHERE @p0 IS NULL",
                    new ParameterSpec("@p0", null, DbType.Int64, null, null, null, typeof(TimeSpan?))))
                {
                    Assert.NotEqual(DbType.Int64, command.Parameters[0].DbType);
                }

                using (System.Data.Common.DbCommand command = db.Ado.CreateCommand(
                    "SELECT 1 WHERE @p0 IS NULL",
                    new ParameterSpec("@p0", null, DbType.Int64, null, null, null, typeof(long?))))
                {
                    Assert.Equal(DbType.Int64, command.Parameters[0].DbType);
                }
            }
        }

        // ───────────────────── ②' 无符号整数（D184） ─────────────────────

        /// <summary>
        /// <b><c>uint</c> 统一按 long 载体绑</b>：声明 <c>Int64</c>、值 <c>(long)value</c>。
        /// <para>
        /// 不用 <c>DbType.UInt32</c> 的依据（真库实测）：SQL Server「没有从 DbType UInt32 到已知
        /// SqlDbType 的映射」、Npgsql「DbType.UInt32 isn't supported」、Oracle 直接
        /// <c>ArgumentException</c> —— 三家都拒，而 <c>uint</c> 全域用 <c>long</c> 装得下且无损。
        /// </para>
        /// </summary>
        [Fact]
        public void 无符号整数_归一为long()
        {
            using (WaahDBLContext db = CreateContext())
            {
                object bound;
                DbType? dbType;

                Resolve(db, DbType.Int64, typeof(uint), uint.MaxValue, out dbType, out bound);

                Assert.Equal(DbType.Int64, dbType);
                Assert.Equal(4294967295L, Assert.IsType<long>(bound));
            }
        }

        /// <summary><b>空 <c>uint?</c></b>：声明 <c>Int64</c>（载体），值为 <c>DBNull</c>。</summary>
        [Fact]
        public void 无符号整数_空值()
        {
            using (WaahDBLContext db = CreateContext())
            {
                object bound;
                DbType? dbType;

                Resolve(db, DbType.Int64, typeof(uint?), null, out dbType, out bound);

                Assert.Equal(DbType.Int64, dbType);
                Assert.Same(DBNull.Value, bound);
            }
        }

        /// <summary>
        /// <b>不误伤 <c>int</c></b>：同为整型，<c>int</c> 的声明与值都必须原样（<c>int</c> 不进 long 载体）。
        /// </summary>
        [Fact]
        public void 无符号整数_不误伤有符号整数()
        {
            using (WaahDBLContext db = CreateContext())
            {
                object bound;
                DbType? dbType;

                Resolve(db, DbType.Int32, typeof(int), 5, out dbType, out bound);

                Assert.Equal(DbType.Int32, dbType);
                Assert.Equal(5, Assert.IsType<int>(bound));
            }
        }

        /// <summary><b><c>Param&lt;uint&gt;</c> 记下声明类型</b>，白名单也能解析 <c>uint</c>。</summary>
        [Fact]
        public void 无符号整数_声明类型与白名单()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => Sql.Raw<bool>("[qty] > @n", Sql.Param<uint>("n", 5u)))
                    .Select(x => new { x.Id })
                    .ToRendered();

                Assert.Equal(typeof(uint), rendered.Parameters[0].ClrType);
            }

            DbType resolved;
            Assert.True(WaahDBL.Metadata.TypeRegistry.TryResolve(typeof(uint), out resolved));
            Assert.Equal(DbType.Int64, resolved);
        }

        // ───────────────────── ③ 非空值不受影响 ─────────────────────

        /// <summary>
        /// <b>非空时长照旧按值转换</b>（ticks → <c>long</c>、interval → 原样、clock → 原样），
        /// 声明类型也照旧。这条是回归位：改造「空值分支」时最容易把非空路径弄坏。
        /// </summary>
        [Fact]
        public void 非空时长_行为不变()
        {
            object bound;
            DbType? dbType;
            TimeSpan value = TimeSpan.FromHours(1);

            using (WaahDBLContext db = CreateContext(TimeSpanStorage.Ticks))
            {
                Resolve(db, DbType.Int64, typeof(TimeSpan?), value, out dbType, out bound);

                Assert.Equal(DbType.Int64, dbType);
                Assert.Equal(value.Ticks, Assert.IsType<long>(bound));
            }

            using (WaahDBLContext db = CreateContext(TimeSpanStorage.Interval))
            {
                Resolve(db, DbType.Int64, typeof(TimeSpan?), value, out dbType, out bound);

                Assert.Null(dbType);
                Assert.Equal(value, Assert.IsType<TimeSpan>(bound));
            }
        }

        /// <summary>
        /// <b>没有声明类型时仍按运行时值类型判定</b>（老行为必须保持）：
        /// 只给 <c>DbType.Int64</c> + <c>TimeSpan</c> 值，仍走时长规则。
        /// </summary>
        [Fact]
        public void 无声明类型_退回运行时类型()
        {
            object bound;
            DbType? dbType;

            using (WaahDBLContext db = CreateContext(TimeSpanStorage.Interval))
            {
                Resolve(db, DbType.Int64, null, TimeSpan.FromHours(2), out dbType, out bound);

                Assert.Null(dbType);
                Assert.Equal(TimeSpan.FromHours(2), Assert.IsType<TimeSpan>(bound));
            }
        }
    }
}
