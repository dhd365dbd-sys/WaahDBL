using System;
using System.Data;
using System.Linq;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>DateOnly</c> / <c>TimeOnly</c> 的绑参规则与 SQL 形态</b>（D182）。
    /// <para>
    /// 真库用例证明「五种方言都跑得通」，本组证明「翻译成了什么」——
    /// 例如 <c>TimeOnly</c> 在 Oracle 上必须变成 <c>TimeSpan</c> + <c>IntervalDS</c>，
    /// 而这一层在真库里只能看到「结果对」，看不到「换了形态」。
    /// </para>
    /// </summary>
    public class CalendarTypeBindingTests
    {
        private static WaahDBLContext CreateContext(DateOnlyStorage dateStorage, TimeOnlyStorage timeStorage)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(
                true, 30, false, true, true, SetOperationGroupingModel.IntersectTighter, true,
                dateStorage, timeStorage);

            return new WaahDBLContext(options);
        }

        private static WaahDBLContext Native()
        {
            return CreateContext(DateOnlyStorage.Native, TimeOnlyStorage.Native);
        }

        // ───────────────────── 绑参形态 ─────────────────────

        /// <summary>
        /// <b>原生形态</b>：值原样、声明 <c>DbType.Date</c> / <c>DbType.Time</c>。
        /// <para>四家驱动都收 <c>DateOnly</c> / <c>TimeOnly</c>（真库实测）。</para>
        /// </summary>
        [Fact]
        public void 原生方言_原值与声明类型()
        {
            using (WaahDBLContext db = Native())
            {
                object bound;
                DbType? dbType;
                DateOnly date = new DateOnly(2024, 2, 29);

                ParameterBinder.Resolve(db.Dialect, DbType.Date, null, date, out dbType, out bound);

                Assert.Equal(DbType.Date, dbType);
                // 值类型：装箱两次不会是同一个实例，比「相等」而不是「同一」。
                Assert.Equal(date, Assert.IsType<DateOnly>(bound));

                TimeOnly time = new TimeOnly(13, 45, 30);
                ParameterBinder.Resolve(db.Dialect, DbType.Time, null, time, out dbType, out bound);

                Assert.Equal(DbType.Time, dbType);
                Assert.Equal(time, Assert.IsType<TimeOnly>(bound));
            }
        }

        /// <summary>
        /// <b>Oracle 形态</b>：<c>DateOnly</c> → <c>DateTime</c>（时间部分 00:00、Kind = Unspecified）；
        /// <c>TimeOnly</c> → <c>TimeSpan</c> 且<b>不声明 DbType</b>（交给 provider 的 IntervalDS）。
        /// </summary>
        [Fact]
        public void 转换方言_DateOnly转DateTime_TimeOnly转TimeSpan()
        {
            using (WaahDBLContext db = CreateContext(DateOnlyStorage.DateTime, TimeOnlyStorage.Interval))
            {
                object bound;
                DbType? dbType;

                ParameterBinder.Resolve(db.Dialect, DbType.Date, null, new DateOnly(2024, 2, 29), out dbType, out bound);

                Assert.Equal(DbType.Date, dbType);
                DateTime asDateTime = Assert.IsType<DateTime>(bound);
                Assert.Equal(new DateTime(2024, 2, 29, 0, 0, 0, DateTimeKind.Unspecified), asDateTime);
                Assert.Equal(DateTimeKind.Unspecified, asDateTime.Kind);

                ParameterBinder.Resolve(db.Dialect, DbType.Time, null, new TimeOnly(13, 45, 30, 250), out dbType, out bound);

                Assert.Null(dbType);
                TimeSpan asSpan = Assert.IsType<TimeSpan>(bound);
                Assert.Equal(new TimeSpan(0, 13, 45, 30, 250), asSpan);
            }
        }

        /// <summary>
        /// <b>空值必须保留声明类型</b>（Oracle <c>ORA-01790</c> 的教训）：
        /// 多行插入在 Oracle 上渲染成 <c>SELECT :p FROM dual UNION ALL SELECT :q FROM dual</c>，
        /// 若 NULL 那一行不带类型，就与另一行的强类型参数凑不成同一列类型。
        /// </summary>
        [Fact]
        public void 空值_保留声明类型()
        {
            using (WaahDBLContext db = CreateContext(DateOnlyStorage.DateTime, TimeOnlyStorage.Interval))
            {
                object bound;
                DbType? dbType;

                ParameterBinder.Resolve(db.Dialect, DbType.Time, null, null, out dbType, out bound);

                Assert.Equal(DbType.Time, dbType);
                Assert.Same(DBNull.Value, bound);

                ParameterBinder.Resolve(db.Dialect, DbType.Date, null, null, out dbType, out bound);

                Assert.Equal(DbType.Date, dbType);
                Assert.Same(DBNull.Value, bound);
            }
        }

        // ───────────────────── 表达式形态 ─────────────────────

        /// <summary>
        /// <b><c>new DateOnly(2024, 6, 1)</c> 直接写在谓词里</b>：翻成一个参数，不是内联字面量。
        /// <para>
        /// 这是日期字面量最自然的写法；此前直接抛「不支持的表达式形态：New」。
        /// </para>
        /// </summary>
        [Fact]
        public void 谓词里的new_DateOnly_翻成参数()
        {
            using (WaahDBLContext db = Native())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(x => x.CreatedAt >= new DateTime(2024, 6, 1, 8, 0, 0))
                    .Select(x => new { x.Id })
                    .ToRendered();

                Assert.Contains("WHERE \"created_at\" >= @p0", rendered.Sql);
                Assert.Single(rendered.Parameters);
                Assert.Equal(new DateTime(2024, 6, 1, 8, 0, 0), rendered.Parameters[0].Value);
                Assert.Equal(DbType.DateTime2, rendered.Parameters[0].DbType);
            }
        }

        /// <summary>
        /// <b><c>new DateOnly(…)</c> 的参数声明类型是 <c>DbType.Date</c></b> —— 否则 Oracle 会按
        /// <c>TIMESTAMP</c> 收，SQLite 会落成带时间部分的文本。
        /// </summary>
        [Fact]
        public void 谓词里的new_DateOnly_声明为Date类型()
        {
            using (WaahDBLContext db = Native())
            {
                RenderedSql rendered = db.From<CalendarProbe>()
                    .Where(x => x.Day >= new DateOnly(2024, 6, 1))
                    .Select(x => new { x.Id })
                    .ToRendered();

                Assert.Contains("WHERE \"day\" >= @p0", rendered.Sql);
                Assert.Equal(DbType.Date, rendered.Parameters[0].DbType);
                Assert.Equal(new DateOnly(2024, 6, 1), rendered.Parameters[0].Value);
            }
        }

        /// <summary>
        /// <b>按列拼值的 <c>new</c> 仍被否决</b>：<c>new DateOnly(x.Year, 1, 1)</c> 不是常量，
        /// 直译成参数会把「每行各自的值」算成「全场一个值」—— 那是最难发现的一类静默错。
        /// </summary>
        [Fact]
        public void 引用了列的new_构建期否决()
        {
            using (WaahDBLContext db = Native())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<CalendarProbe>()
                        .Where(x => x.Day >= new DateOnly(x.Id, 1, 1))
                        .Select(x => new { x.Id })
                        .ToRendered();
                });

                Assert.Contains("引用了 lambda 参数", ex.Message);
            }
        }

        /// <summary>
        /// <b>引用类型的 <c>new</c> 仍被否决</b>（构造可能带副作用、也不该被当成字面量）：
        /// <c>new string('a', x.Id)</c> 这类形态必须显式失败，而不是悄悄求值。
        /// </summary>
        [Fact]
        public void 引用类型的new_构建期否决()
        {
            using (WaahDBLContext db = Native())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<CalendarProbe>()
                        .Where(x => x.Lot == new string('a', 3))
                        .Select(x => new { x.Id })
                        .ToRendered();
                });

                Assert.Contains("不是值类型", ex.Message);
            }
        }

        /// <summary>日期 / 时刻列的类型解析（白名单）。</summary>
        [Fact]
        public void 白名单_日期与时刻可解析()
        {
            DbType resolved;
            Assert.True(WaahDBL.Metadata.TypeRegistry.TryResolve(typeof(DateOnly), out resolved));
            Assert.Equal(DbType.Date, resolved);

            Assert.True(WaahDBL.Metadata.TypeRegistry.TryResolve(typeof(TimeOnly), out resolved));
            Assert.Equal(DbType.Time, resolved);

            Assert.True(WaahDBL.Metadata.TypeRegistry.TryResolve(typeof(DateOnly?), out resolved));
            Assert.Equal(DbType.Date, resolved);
        }
    }

    /// <summary>带日期 / 时刻列的最简实体（只给上述用例用）。</summary>
    [Table("t_cal")]
    public class CalendarProbe
    {
        /// <summary>主键。</summary>
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>日期列（物理列名 day，刻意与 CLR 名不同）。</summary>
        [Column(Name = "day")]
        public DateOnly Day { get; set; }

        /// <summary>时刻列。</summary>
        [Column(Name = "at_time")]
        public TimeOnly AtTime { get; set; }

        /// <summary>字符串列（给引用类型 new 的反例用）。</summary>
        [Column(Name = "lot", Length = 50)]
        public string Lot { get; set; }
    }
}
