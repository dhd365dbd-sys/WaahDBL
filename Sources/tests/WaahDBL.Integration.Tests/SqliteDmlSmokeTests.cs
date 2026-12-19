using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Integration.Tests
{
    /// <summary>DML 冒烟实体：列名刻意与属性名不同（<c>[Column(Name = …)]</c>），以踩住 P13/Bug2 的触发条件。</summary>
    [Table("t_dml")]
    public class DmlRow
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 4)]
        public decimal Qty { get; set; }

        [Column(Name = "created_at")]
        public DateTime CreatedAt { get; set; }

        [Column(Name = "uid")]
        public Guid Uid { get; set; }

        [Column(Name = "active")]
        public bool Active { get; set; }

        [Column(Name = "note")]
        public string Note { get; set; }
    }

    /// <summary>OUTPUT 物化用的具名 DTO（可写属性 ⇒ 走「Activator + 属性赋值」路径）。</summary>
    public class DmlNameOnly
    {
        public string Name { get; set; }
    }

    /// <summary>
    /// SQLite DML / 类型往返冒烟（P13）。<b>与 <see cref="SqliteSmokeTests"/> 分开成独立类</b>，
    /// 因为 <see cref="SqliteFixture"/> 每次构造都用一个<b>唯一库名</b>的内存库（见其类注释），
    /// 所以本类有自己的库、自带自己的表，不会污染 <c>SqliteSmokeTests</c> 里「t_material 共 4 行」这类断言。
    /// <para>
    /// 本类盯的是「<b>DML 真跑</b>」这条此前只有渲染金样的路径，重点是 P13 修复的 Bug2：
    /// <c>InsertBuilder.Values</c> 曾拿 DB 列名去按属性名反查列元数据 ⇒ 多行插入 NRE。
    /// </para>
    /// </summary>
    public class SqliteDmlSmokeTests : IClassFixture<SqliteFixture>
    {
        private readonly SqliteFixture _fixture;

        public SqliteDmlSmokeTests(SqliteFixture fixture)
        {
            _fixture = fixture;
            EnsureSchema();
        }

        // ─────────────────── ① 多行 INSERT（Bug2 的真库闸门） ───────────────────

        [Fact]
        public void 多行插入_列名与属性名不同_真落库()
        {
            string tag = Tag("BULK");

            int affected;
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<DmlRow> rows = new List<DmlRow>();
                for (int i = 0; i < 3; i++)
                {
                    DmlRow row = new DmlRow();
                    row.Name = tag + "-" + i;
                    row.Note = "n" + i;
                    rows.Add(row);
                }

                affected = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(rows)
                    .Execute();
            }

            Assert.Equal(3, affected);

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<DmlRow> found = db.From<DmlRow>()
                    .Where(x => x.Name.StartsWith(tag))
                    .Select(x => x).OrderBy<DmlRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(3, found.Count);
                Assert.Equal(tag + "-0", found[0].Name);
                Assert.Equal("n0", found[0].Note);
                Assert.Equal(tag + "-2", found[2].Name);
            }
        }

        // ─────────────────── ② 单行 INSERT / UPDATE / DELETE 的影响行数 ───────────────────

        [Fact]
        public void 单行插入_影响行数为1_且自增Id可读回()
        {
            string tag = Tag("ONE");

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                int affected = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = tag, Note = "hello" })
                    .Execute();

                Assert.Equal(1, affected);
            }

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<DmlRow> found = db.From<DmlRow>()
                    .Where(x => x.Name == tag)
                    .ToList();

                Assert.Single(found);
                Assert.True(found[0].Id > 0);
                Assert.Equal("hello", found[0].Note);
            }
        }

        [Fact]
        public void 更新_影响行数正确_无匹配行返回0()
        {
            string tag = Tag("UPD");

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = tag, Note = "before" })
                    .Execute();
            }

            int hit;
            int miss;
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                hit = db.Update<DmlRow>()
                    .Set(x => x.Note, "after")
                    .Where(x => x.Name == tag)
                    .Execute();

                miss = db.Update<DmlRow>()
                    .Set(x => x.Note, "never")
                    .Where(x => x.Name == tag + "-NO-SUCH")
                    .Execute();
            }

            Assert.Equal(1, hit);
            Assert.Equal(0, miss);

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<DmlRow> found = db.From<DmlRow>().Where(x => x.Name == tag).ToList();
                Assert.Single(found);
                Assert.Equal("after", found[0].Note);
            }
        }

        [Fact]
        public void 删除_影响行数正确_行真的消失()
        {
            string tag = Tag("DEL");

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = tag, Note = "d" })
                    .Execute();
            }

            int affected;
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                affected = db.Delete<DmlRow>().Where(x => x.Name == tag).Execute();
            }

            Assert.Equal(1, affected);

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                Assert.Empty(db.From<DmlRow>().Where(x => x.Name == tag).ToList());
            }
        }

        // ─────────────────── ③ 类型往返（SQLite 无原生日期/Guid，靠 text 兜底） ───────────────────

        [Fact]
        public void 类型往返_DateTime_Guid_decimal_bool_与显式null()
        {
            string tag = Tag("TYPES");
            DateTime when = new DateTime(2026, 9, 21, 1, 30, 0);
            Guid uid = Guid.NewGuid();

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                int affected = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Qty, x.CreatedAt, x.Uid, x.Active, x.Note })
                    .Values(new DmlRow { Name = tag, Qty = 1234.5678m, CreatedAt = when, Uid = uid, Active = true, Note = null })
                    .Execute();

                Assert.Equal(1, affected);
            }

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<DmlRow> found = db.From<DmlRow>().Where(x => x.Name == tag).ToList();

                Assert.Single(found);
                DmlRow row = found[0];
                Assert.Equal(1234.5678m, row.Qty);
                Assert.Equal(when, row.CreatedAt);
                Assert.Equal(uid, row.Uid);
                Assert.True(row.Active);
                Assert.Null(row.Note);       // 显式 null 往返
            }
        }

        // ─────────────────── ④ 渲染快照（Bug3 的真库闸门） ───────────────────

        [Fact]
        public void 同一上下文内两次渲染_先交出的参数表不被篡改()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                RenderedSql snapshot = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = "SNAP-A", Note = "a" })
                    .ToRendered();

                // 中间插一次列数完全不同的渲染（渲染器实例是 Context 级复用的）。
                RenderedSql other = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name })
                    .Values(new DmlRow { Name = "SNAP-B" })
                    .ToRendered();

                Assert.Equal(2, snapshot.Parameters.Count);
                Assert.Equal("SNAP-A", snapshot.Parameters[0].Value);
                Assert.Equal("a", snapshot.Parameters[1].Value);
                Assert.Single(other.Parameters);
                Assert.Equal("SNAP-B", other.Parameters[0].Value);
            }
        }

        // ─────────────────── ⑤ OUTPUT/RETURNING 真跑（V32 匿名类型物化闸门） ───────────────────
        //
        // ⚠️ 这一段是 **Bug4 的最终验收**。Core 侧的用例只断言 ToRendered() 渲染出的字符串
        //    —— 而 Bug4 的真实缺口在**物化层**：匿名类型属性只读、且只有带参构造，
        //    `Activator.CreateInstance<T>() + 属性赋值` 那条路必然失败。
        //    光给解析加 NewExpression 分支，ToList() 照样炸。SQLite 支持 RETURNING
        //    ⇒ 这里能真跑，是唯一能证明「真支持」而不是「看起来支持」的地方。

        [Fact]
        public void 插入_RETURNING匿名类型_真跑并物化()
        {
            string tag = Tag("ANON");

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 匿名类型：属性只读、只有带参构造 ⇒ 必须走「按构造参数序」物化。
                List<object> rows = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = tag, Note = "anon" })
                    .Output<object>(i => new { i.Id, i.Name })
                    .ToList();

                Assert.Single(rows);

                // object 是擦除类型，只能靠反射读回匿名类型的两个属性。
                object row = rows[0];
                Type type = row.GetType();
                int id = (int)type.GetProperty("Id").GetValue(row, null);
                string name = (string)type.GetProperty("Name").GetValue(row, null);

                Assert.True(id > 0, "自增 Id 应被 RETURNING 带回来，实际 " + id);
                Assert.Equal(tag, name);
            }
        }

        [Fact]
        public void 插入_RETURNING匿名类型_列别名取属性名_列位置取列名()
        {
            string tag = Tag("ANON2");

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 列名 name ≠ 属性名 Name ⇒ 若把两者搞混，这里读回来的东西就是错的。
                object row = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name })
                    .Values(new DmlRow { Name = tag })
                    .Output<object>(i => new { i.Name })
                    .ToList()[0];

                // 匿名类型的属性名就是 Name（与实体属性名同名），值必须是刚插进去的 tag。
                Assert.Equal(tag, (string)row.GetType().GetProperty("Name").GetValue(row, null));
            }
        }

        [Fact]
        public void 更新_RETURNING匿名类型_双参新旧对照_真跑()
        {
            string tag = Tag("ANONUPD");

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 先插一行待改。
                List<object> inserted = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = tag, Note = "before" })
                    .Output<object>(i => new { i.Id })
                    .ToList();

                int id = (int)inserted[0].GetType().GetProperty("Id").GetValue(inserted[0], null);

                // ⚠️ SQLite 的 RETURNING 只认新行（无 inserted/deleted 伪表）。
                //    Update 的 Output 只有**双参**重载（inserted, deleted）——
                //    PG/SQLite 的 provider 会忽略伪表名，故这里写双参、
                //    只用第一个（inserted）取更新后的值。
                List<object> updated = db.Update<DmlRow>()
                    .Set(x => x.Note, "after")
                    .Where(x => x.Id == id)
                    .Output<object>((i, d) => new { i.Id, i.Note })
                    .ToList();

                Assert.Single(updated);
                object row = updated[0];
                Assert.Equal(id, (int)row.GetType().GetProperty("Id").GetValue(row, null));
                Assert.Equal("after", (string)row.GetType().GetProperty("Note").GetValue(row, null));
            }
        }

        [Fact]
        public void 删除_RETURNING匿名类型_真跑并物化()
        {
            string tag = Tag("ANONDEL");

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<object> inserted = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = tag, Note = "todelete" })
                    .Output<object>(i => new { i.Id })
                    .ToList();

                int id = (int)inserted[0].GetType().GetProperty("Id").GetValue(inserted[0], null);

                List<object> deleted = db.Delete<DmlRow>()
                    .Where(x => x.Id == id)
                    .Output<object>(d => new { d.Id, d.Name })
                    .ToList();

                Assert.Single(deleted);
                object row = deleted[0];
                Assert.Equal(id, (int)row.GetType().GetProperty("Id").GetValue(row, null));
                Assert.Equal(tag, (string)row.GetType().GetProperty("Name").GetValue(row, null));
            }
        }

        [Fact]
        public void 插入_RETURNING具名DTO_真跑并物化_正对照()
        {
            string tag = Tag("DTO");

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 正对照：具名 DTO（可写属性）走的是原有「Activator + 属性赋值」路径，
                // 不能被匿名类型的改造误伤。
                List<DmlNameOnly> rows = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name })
                    .Values(new DmlRow { Name = tag })
                    .Output<DmlNameOnly>(i => new DmlNameOnly { Name = i.Name })
                    .ToList();

                Assert.Single(rows);
                Assert.Equal(tag, rows[0].Name);
            }
        }

        [Fact]
        public void 插入_RETURNING标量_真跑并物化_正对照()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 正对照：标量路径（Output<int>(i => i.Id)）不能被匿名类型的改造误伤 ——
                // 它与匿名类型在 _resultProperties == null 上撞同一分支，靠 _ctor 区分。
                List<int> ids = db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name })
                    .Values(new DmlRow { Name = Tag("SCALAR") })
                    .Output<int>(i => i.Id)
                    .ToList();

                Assert.Single(ids);
                Assert.True(ids[0] > 0);
            }
        }

        // ─────────────────── ③ 事务真跑（P22 补的覆盖缺口） ───────────────────
        //
        // 为什么这一段非补不可（负向验证逼出来的）：
        //   P22 修 Bug1（事务双重开启）时做负向验证，把「最外层不发 BEGIN」换回「发 BEGIN」，
        //   Core 恰好 12 条红、Dialect 850 条纹丝不动 —— 这都对；但 **Integration 19 条也全绿**。
        //   一查：本项目的真库冒烟**从来没有一条用例调过 db.BeginTransaction()**。
        //   也就是说，「执行层在真库上事务能不能开」这件事，此前**零覆盖**：
        //   而 Bug1 的原始症状恰恰是 SQLite 硬报错 `cannot start a transaction within a transaction`，
        //   是**只有真库才看得见**的（假连接根本不发那条多余的 BEGIN，见 FakeConnection 不写 SqlLog）。
        //   ⇒ 下面这段把「真库上事务能开 / 能提交 / 能回滚 / 能嵌套」钉死。

        [Fact]
        public void 事务_提交后数据真落库_且执行不抛()
        {
            string tag = Tag("TX-COMMIT");

            using (WaahDBLContext db = _fixture.CreateContext())
            using (WaahDBLTransaction tran = db.BeginTransaction())
            {
                // Bug1（双开）在这行之后第一次发 SQL 时就会炸：
                // SQLite 报 "cannot start a transaction within a transaction"。
                db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = tag, Note = "in-tx" })
                    .Execute();

                tran.Commit();
            }

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<DmlRow> found = db.From<DmlRow>().Where(x => x.Name == tag).ToList();
                Assert.Single(found);
                Assert.Equal("in-tx", found[0].Note);
            }
        }

        [Fact]
        public void 事务_未提交时回滚_数据不落库()
        {
            string tag = Tag("TX-ROLLBACK");

            using (WaahDBLContext db = _fixture.CreateContext())
            using (WaahDBLTransaction tran = db.BeginTransaction())
            {
                db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = tag, Note = "will-be-gone" })
                    .Execute();

                tran.Rollback();
            }

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<DmlRow> found = db.From<DmlRow>().Where(x => x.Name == tag).ToList();
                Assert.Empty(found);
            }
        }

        [Fact]
        public void 事务_内层回滚_只撤销内层_外层仍可提交()
        {
            string outerTag = Tag("TX-OUTER");
            string innerTag = Tag("TX-INNER");

            using (WaahDBLContext db = _fixture.CreateContext())
            using (WaahDBLTransaction outer = db.BeginTransaction())
            {
                db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = outerTag, Note = "kept" })
                    .Execute();

                using (WaahDBLTransaction inner = db.BeginTransaction())
                {
                    db.InsertInto<DmlRow>()
                        .Columns(x => new { x.Name, x.Note })
                        .Values(new DmlRow { Name = innerTag, Note = "dropped" })
                        .Execute();

                    inner.Rollback();   // 只回滚到内层保存点
                }

                outer.Commit();
            }

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                Assert.Single(db.From<DmlRow>().Where(x => x.Name == outerTag).ToList());
                Assert.Empty(db.From<DmlRow>().Where(x => x.Name == innerTag).ToList());
            }
        }

        [Fact]
        public void 事务_隔离级别_可读可提交_驱动接管不抛()
        {
            // P22 起隔离级别**不再由本框架拼 SQL**（旧的路子是先 BeginTransaction(level)
            // 再补发一条 `SET TRANSACTION ISOLATION LEVEL ...` / `BEGIN ISOLATION LEVEL ...`），
            // 而是整个交给 ADO.NET 的 BeginTransaction(level)。
            // SQLite 驱动对 IsolationLevel 的支持面很窄（只有 ReadUncommitted 语义上说得通），
            // 所以这里只钉「接受隔离级别重载、能开能提交」这一条，不断言驱动的具体行为。
            string tag = Tag("TX-ISO");

            using (WaahDBLContext db = _fixture.CreateContext())
            using (WaahDBLTransaction tran = db.BeginTransaction(System.Data.IsolationLevel.Serializable))
            {
                db.InsertInto<DmlRow>()
                    .Columns(x => new { x.Name, x.Note })
                    .Values(new DmlRow { Name = tag, Note = "iso" })
                    .Execute();

                tran.Commit();
            }

            using (WaahDBLContext db = _fixture.CreateContext())
            {
                Assert.Single(db.From<DmlRow>().Where(x => x.Name == tag).ToList());
            }
        }

        // ─────────────────── 基建 ───────────────────

        /// <summary>每个用例用唯一名字前缀，避免同类内用例互相污染（xunit 同类内顺序不定）。</summary>
        private static string Tag(string prefix)
        {
            return prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        /// <summary>
        /// 自建本类专用的表。表属于本类（DML 冒烟），不进共享 fixture，
        /// 免得给 <see cref="SqliteSmokeTests"/> 的用例加隐性依赖。
        /// <para>
        /// <b>⚠️ 这里的 NOT NULL 是必需的，不是随手加的（P26）</b>：本类大量用例只插
        /// <c>name/note</c> 两列就回读整行，而实体 <see cref="DmlRow"/> 的
        /// <c>Qty/CreatedAt/Uid/Active</c> 都是<b>非空值类型</b>。列若可空，回读时那几列就是 NULL，
        /// 物化会抛「NULL 无法装进非空值类型」（P26 守卫）。
        /// <br/>
        /// 本质上这是<b>测试自己把模型写错了</b>：实体声明「这列永远有值」，
        /// 建表却允许 NULL、插入也不给值 —— 契约两边不一致。
        /// 把列声明成 NOT NULL 是让两边契约一致的最小改法（而不是把属性改成可空，
        /// 那会让「类型往返」这条要验的能力失去意义）。
        /// </para>
        /// </summary>
        private void EnsureSchema()
        {
            using (SqliteConnection connection = new SqliteConnection(_fixture.ConnectionString))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "CREATE TABLE IF NOT EXISTS t_dml ("
                        + "  Id INTEGER PRIMARY KEY AUTOINCREMENT,"
                        + "  name TEXT,"
                        + "  qty TEXT NOT NULL DEFAULT '0',"
                        + "  created_at TEXT NOT NULL DEFAULT '2000-01-01',"
                        + "  uid TEXT NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',"
                        + "  active INTEGER NOT NULL DEFAULT 0,"
                        + "  note TEXT);";
                    command.ExecuteNonQuery();
                }
            }
        }
    }
}
