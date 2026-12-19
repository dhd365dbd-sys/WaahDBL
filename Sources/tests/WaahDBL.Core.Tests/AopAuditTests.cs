using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 值审计（<c>db.Aop.AuditValue</c>）—— Core 层验证。
    /// <para>
    /// 这一层验的是「机制」：事件在<b>渲染期</b>触发、携带的表/列/行号对不对、
    /// 改写<b>真的进了参数清单</b>（不是只改了事件字段）、表达式赋值怎么处理、
    /// 无订阅者时是否零改动。真实落库效果由 <c>WaahDBL.RealDb.Tests/28-Audit</c> 覆盖。
    /// </para>
    /// <para>
    /// 断言一律看 <c>ToRendered().Parameters</c>（最终要绑给驱动的值），
    /// <b>不看</b> <c>e.NewValue</c> —— 前者才能证明「改写落地」。
    /// </para>
    /// </summary>
    public class AopAuditTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>取参数清单里的所有值（按渲染顺序）。</summary>
        private static object[] Values(RenderedSql rendered)
        {
            object[] values = new object[rendered.Parameters.Count];
            for (int i = 0; i < rendered.Parameters.Count; i++)
            {
                values[i] = rendered.Parameters[i].Value;
            }

            return values;
        }

        // ─────────────────────────── INSERT ───────────────────────────

        [Fact]
        public void Insert_改写真的进了参数清单()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    if (e.Column.PropertyName == "Name")
                    {
                        e.NewValue = "audited";
                    }
                };

                RenderedSql rendered = db.InsertInto<AuditProbeRow>()
                    .Columns(r => new { r.Id, r.Name })
                    .Values(new AuditProbeRow { Id = 1, Name = "raw" })
                    .ToRendered();

                // ① 渲染产物里的参数值被换掉了（不是只在事件里改了个字段）
                Assert.Equal("1,audited", string.Join(",", Array.ConvertAll(Values(rendered), v => Convert.ToString(v))));

                // ② SQL 本身没变形：仍是两个占位符，列还是那两列
                Assert.Contains("INSERT INTO", rendered.Sql);
                Assert.Equal(2, rendered.Parameters.Count);
            }
        }

        [Fact]
        public void Insert_事件带类别_表身份_行号_实体()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopAuditValueEventArgs> seen = new List<AopAuditValueEventArgs>();
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e) { seen.Add(e); };

                AuditProbeRow firstRow = new AuditProbeRow { Id = 1, Name = "a" };
                AuditProbeRow secondRow = new AuditProbeRow { Id = 2, Name = "b" };

                db.InsertInto<AuditProbeRow>()
                    .Columns(r => new { r.Id, r.Name })
                    .Values(firstRow)
                    .Values(secondRow)
                    .ToRendered();

                Assert.Equal(4, seen.Count);   // 2 行 × 2 列

                AopAuditValueEventArgs first = seen[0];
                Assert.Equal(AopAuditKind.Insert, first.Kind);
                Assert.Equal("dbo", first.Table.Schema);
                Assert.Equal("t_audit", first.Table.TableName);
                Assert.Equal(typeof(AuditProbeRow), first.Table.EntityType);
                Assert.False(first.Table.IsTemp);
                Assert.Null(first.Table.Alias);
                Assert.Equal("Id", first.Column.PropertyName);
                Assert.Equal("Id", first.Column.ColumnName);   // 未写 Name ⇒ 列名 = 属性名原样
                Assert.Equal("Id", first.Property.Name);
                Assert.Equal(0, first.RowIndex);
                Assert.False(first.IsComputed);
                // D194：单实体 Values(row) 与批量一样携带源实体（位置参数路径已不存在）。
                Assert.Same(firstRow, first.Entity);

                // 第二行是第二个「行号」
                Assert.Equal(1, seen[2].RowIndex);
                Assert.Same(secondRow, seen[2].Entity);
            }
        }

        [Fact]
        public void Insert_实体批量_带实体对象与行号()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopAuditValueEventArgs> seen = new List<AopAuditValueEventArgs>();
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e) { seen.Add(e); };

                AuditProbeRow a = new AuditProbeRow { Id = 1, Name = "a" };
                AuditProbeRow b = new AuditProbeRow { Id = 2, Name = "b" };

                db.InsertInto<AuditProbeRow>().Columns(r => new { r.Id, r.Name })
                    .Values(new[] { a, b })
                    .ToRendered();

                Assert.Equal(4, seen.Count);
                Assert.Same(a, seen[0].Entity);
                Assert.Same(b, seen[2].Entity);
                Assert.Equal(1, seen[2].RowIndex);
            }
        }

        [Fact]
        public void Insert_分表覆盖_审计记的是真实物理表名()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopAuditValueEventArgs> seen = new List<AopAuditValueEventArgs>();
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e) { seen.Add(e); };

                db.InsertInto<AuditProbeRow>(db.Table("t_audit_202601"))
                    .Columns(r => new { r.Id, r.Name })
                    .Values(new AuditProbeRow { Id = 1, Name = "a" })
                    .ToRendered();

                // 记成实体默认表名 = 审计台账把「写到哪张分表」记错了
                Assert.Equal("t_audit_202601", seen[0].Table.TableName);
                Assert.Contains("t_audit_202601", seen[0].Table.ToString());
            }
        }

        [Fact]
        public void 无订阅者_值原样不动()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                RenderedSql rendered = db.InsertInto<AuditProbeRow>()
                    .Columns(r => new { r.Id, r.Name })
                    .Values(new AuditProbeRow { Id = 1, Name = "raw" })
                    .ToRendered();

                Assert.Equal("1,raw", string.Join(",", Array.ConvertAll(Values(rendered), v => Convert.ToString(v))));
            }
        }

        // ─────────────────────────── UPDATE ───────────────────────────

        [Fact]
        public void Update_Set常量_改写进了参数清单()
        {
            FakeConnection connection = new FakeConnection();
            DateTime stamp = new DateTime(2026, 11, 6, 10, 0, 0, DateTimeKind.Utc);

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    if (e.Kind == AopAuditKind.Update && e.Column.PropertyName == "UpdatedAt" && e.NewValue == null)
                    {
                        e.NewValue = stamp;
                    }
                };

                RenderedSql rendered = db.Update<AuditProbeRow>()
                    .Set(r => r.UpdatedAt, (DateTime?)null)
                    .Where(r => r.Id == 1)
                    .ToRendered();

                Assert.Contains(stamp, Values(rendered));
                Assert.DoesNotContain(null, Values(rendered));
            }
        }

        /// <summary>
        /// <b>表达式赋值</b>（<c>SET Qty = Qty + 1</c>）：执行前根本没有「新值」可给，
        /// 只能报 <c>IsComputed</c>；不给值 ⇒ 表达式原样保留。
        /// </summary>
        [Fact]
        public void Update_Set表达式_报IsComputed且不动表达式()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopAuditValueEventArgs> seen = new List<AopAuditValueEventArgs>();
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e) { seen.Add(e); };

                RenderedSql rendered = db.Update<AuditProbeRow>()
                    .Set(r => r.Qty, r => r.Qty + 1)
                    .Where(r => r.Id == 1)
                    .ToRendered();

                Assert.Single(seen);
                Assert.True(seen[0].IsComputed);
                Assert.Null(seen[0].NewValue);
                Assert.False(seen[0].ValueChanged);
                Assert.Equal(AopAuditKind.Update, seen[0].Kind);

                // 表达式没被换掉（SQL 里仍是「列 + 参数」，不是单个参数）
                Assert.Contains("+", rendered.Sql);
            }
        }

        [Fact]
        public void Update_表达式可以被常量覆盖()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    if (e.IsComputed)
                    {
                        e.NewValue = 99;
                    }
                };

                RenderedSql rendered = db.Update<AuditProbeRow>()
                    .Set(r => r.Qty, r => r.Qty + 1)
                    .Where(r => r.Id == 1)
                    .ToRendered();

                // 覆盖后：SET qty = @p（99），不再是 qty + 1
                Assert.DoesNotContain("+", rendered.Sql);
                Assert.Contains(99, Values(rendered));
            }
        }

        [Fact]
        public void Update_单语句_行号为空_实体为空()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<AopAuditValueEventArgs> seen = new List<AopAuditValueEventArgs>();
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e) { seen.Add(e); };

                db.Update<AuditProbeRow>().Set(r => r.Name, "x").Where(r => r.Id == 1).ToRendered();

                Assert.Single(seen);
                Assert.Null(seen[0].RowIndex);
                Assert.Null(seen[0].Entity);
                Assert.Equal("t_audit", seen[0].Table.TableName);
            }
        }

        /// <summary>
        /// <b>实体批量：审计给每行打了不同的值 → 必须渲染成 CASE。</b>
        /// <para>
        /// 这条盯的是最容易踩的坑：若「整块同值」判断用的是<b>审计前</b>的值（两行都是 null），
        /// 语句会被合并成一条常量 SET，第 2 行静默拿到第 1 行的时间戳 —— 看起来完全正常，
        /// 数据却错了。所以这里断言「CASE 存在」且「两个值都在参数里」。
        /// </para>
        /// </summary>
        [Fact]
        public void Update_实体批量_审计后值不同_必须渲染CASE而不是常量()
        {
            FakeConnection connection = new FakeConnection();
            DateTime t1 = new DateTime(2026, 11, 6, 10, 0, 0, DateTimeKind.Utc);
            DateTime t2 = new DateTime(2026, 11, 6, 11, 0, 0, DateTimeKind.Utc);
            int index = 0;

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    if (e.Column.PropertyName != "UpdatedAt")
                    {
                        return;
                    }

                    // 每行给不同的时间戳（模拟「每行执行时刻不同」）
                    e.NewValue = e.RowIndex == 0 ? t1 : t2;
                    index++;
                };

                AuditProbeRow a = new AuditProbeRow { Id = 1, Name = "a", UpdatedAt = null };
                AuditProbeRow b = new AuditProbeRow { Id = 2, Name = "b", UpdatedAt = null };

                RenderedSql rendered = db.Update<AuditProbeRow>()
                    .Set(r => r.Name)
                    .Set(r => r.UpdatedAt)
                    .Values(new[] { a, b })
                    .ToRendered();

                Assert.Equal(2, index);

                object[] values = Values(rendered);
                Assert.Contains(t1, values);
                Assert.Contains(t2, values);

                // 两列（name / updated_at）逐行都不同 ⇒ 必须**各自**渲染成 CASE。
                // 只数到 1 个 CASE 说明其中一列被合并成了常量（正是本题要抓的 bug）。
                int caseCount = System.Text.RegularExpressions.Regex.Matches(
                    rendered.Sql, "CASE", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
                Assert.Equal(2, caseCount);
                Assert.Contains("updated_at", rendered.Sql);
            }
        }

        // ─────────────────────────── UPSERT ───────────────────────────

        // UPSERT 的审计在真库套件（28-Audit × 五方言）里验：
        // Core 的 TestDialect 能力位 SupportsUpsert = false（替身不模拟方言差异），
        // 在这里开一位就等于凭空造一个「假方言能跑 UPSERT」的假设，不如交给真方言 + 真库。

        // ─────────────────────────── 边界 ───────────────────────────

        [Fact]
        public void Delete_不触发值审计()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                int count = 0;
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e) { count++; };

                db.Delete<AuditProbeRow>().Where(r => r.Id == 1).ToRendered();

                // 删除没有「值」可审：值钩子改不了语句类型，也不该假装有值
                Assert.Equal(0, count);
            }
        }

        [Fact]
        public void 裸SQL_不触发值审计()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                int count = 0;
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e) { count++; };

                db.Ado.ExecuteSql("UPDATE t SET a = 1");

                // 框架不知道裸 SQL 里哪一列是哪一列，猜一个就是撒谎
                Assert.Equal(0, count);
            }
        }

        [Fact]
        public void 审计处理器抛异常_原样上抛且SQL不发出()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e)
                {
                    throw new NotSupportedException("audit failed");
                };

                Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<AuditProbeRow>().Set(r => r.Name, "x").Where(r => r.Id == 1).Execute();
                });

                // 连命令都不该创建（渲染期就炸了，比「发出去了才发现」安全得多）
                Assert.Empty(connection.SqlLog);
            }
        }

        [Fact]
        public void 只订阅AuditValue_不包装命令()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Aop.AuditValue += delegate(object s, AopAuditValueEventArgs e) { };

                using (System.Data.Common.DbCommand command = db.Ado.CreateCommand("SELECT 1"))
                {
                    // 值审计在渲染期，与命令包装无关；只为审计订阅不该付装饰器的代价
                    Assert.False(command is WaahDBL.Execution.AopDbCommand);
                }
            }
        }
    }

    /// <summary>值审计用例的实体探针（表名只为生成 SQL，假连接不建表）。</summary>
    [Table("t_audit", Schema = "dbo")]
    public class AuditProbeRow
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 20)]
        public string Name { get; set; }

        public int Qty { get; set; }

        [Column(Name = "updated_at")]
        public DateTime? UpdatedAt { get; set; }
    }
}
