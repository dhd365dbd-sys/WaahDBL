using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ValueConversion
{
    /// <summary>
    /// <b>D 组：查询条件里的值转换</b>（D289 穷举清单）。
    /// <para>
    /// 这组是最容易漏的：写/读路径都接好了，但 <c>Where</c> 里的<b>常量</b>是另一条路
    /// （翻译期 → 参数化），转换器可能根本没机会参与。
    /// </para>
    /// </summary>
    public class D_QueryConditionTests : VcTestBase
    {
        /// <summary>D1：<c>Where(x => x.Status == Enum.Active)</c>（字面量常量）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void D1_Where里的枚举字面量()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (1, 'A', NULL, '', 0, 'a')");
                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (2, 'C', NULL, '', 0, 'b')");

                List<VcProbe> rows = db.From<VcProbe>("v")
                    .Where(v => v.Status == VcStatus.Active)
                    .ToList();

                Assert.Single(rows);
                Assert.Equal(1, rows[0].Id);
            }
        }

        /// <summary>D2：<c>Where(x => x.Status == localVar)</c>（闭包变量）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void D2_Where里的闭包变量()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (1, 'A', NULL, '', 0, 'a')");
                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (2, 'C', NULL, '', 0, 'b')");

                VcStatus wanted = VcStatus.Closed;

                List<VcProbe> rows = db.From<VcProbe>("v")
                    .Where(v => v.Status == wanted)
                    .ToList();

                Assert.Single(rows);
                Assert.Equal(2, rows[0].Id);
            }
        }

        /// <summary>D3：<c>Where(x => list.Contains(x.Status))</c>（IN 列表）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void D3_Where里的IN列表()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (1, 'A', NULL, '', 0, 'a')");
                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (2, 'C', NULL, '', 0, 'b')");
                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (3, 'D', NULL, '', 0, 'c')");

                List<VcStatus> wanted = new List<VcStatus> { VcStatus.Active, VcStatus.Closed };

                List<VcProbe> rows = db.From<VcProbe>("v")
                    .Where(v => wanted.Contains(v.Status))
                    .ToList();

                Assert.Equal(2, rows.Count);
            }
        }

        /// <summary>D4：<c>Delete&lt;T&gt;().Where(x => x.Status == ...)</c>。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void D4_Delete的Where条件()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (1, 'A', NULL, '', 0, 'a')");
                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (2, 'C', NULL, '', 0, 'b')");

                int deleted = db.Delete<VcProbe>()
                    .Where(v => v.Status == VcStatus.Active)
                    .Execute();

                Assert.Equal(1, deleted);

                // 剩下的应该是 id=2
                List<VcProbe> rest = db.From<VcProbe>("v").ToList();
                Assert.Single(rest);
                Assert.Equal(2, rest[0].Id);
            }
        }

        /// <summary>D5：<c>Update&lt;T&gt;().Where(x => x.Status == ...)</c>。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void D5_Update的Where条件()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (1, 'A', NULL, '', 0, 'a')");
                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (2, 'C', NULL, '', 0, 'b')");

                int updated = db.Update<VcProbe>()
                    .Set(v => v.Name, "hit")
                    .Where(v => v.Status == VcStatus.Active)
                    .Execute();

                Assert.Equal(1, updated);
                Assert.Equal("hit", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT name FROM vc_probe WHERE id = 1")));
                Assert.Equal("b", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT name FROM vc_probe WHERE id = 2")));
            }
        }
    }

    /// <summary>
    /// <b>C 组：写路径</b>。重点验证除 <c>Insert</c> 之外的写入入口。
    /// </summary>
    public class C_WriteTests : VcTestBase
    {
        /// <summary>C2：<c>Update&lt;T&gt;().Set(x =&gt; x.Status, value)</c>。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void C2_Update的Set()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (1, 'D', NULL, '', 0, 'a')");

                db.Update<VcProbe>()
                    .Set(v => v.Status, VcStatus.Closed)
                    .Where(v => v.Id == 1)
                    .Execute();

                // 库里应该是 'C'（不是数字 2）
                Assert.Equal("C", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT status FROM vc_probe WHERE id = 1")));
            }
        }

        /// <summary>C3：实体批量 Update（Values(IEnumerable)）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void C3_Update多列Set()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.Ado.ExecuteSql(
                    "INSERT INTO vc_probe (id, status, opt_status, secret, amount, name) VALUES (1, 'D', NULL, '', 0, 'a')");

                // 多列 Set（每列都走一次转换 → 验证批量写路径的每个值都转换）
                db.Update<VcProbe>()
                    .Set(v => v.Status, VcStatus.Active)
                    .Set(v => v.Secret, "zz")
                    .Set(v => v.Amount, 5.00m)
                    .Set(v => v.Name, "updated")
                    .Where(v => v.Id == 1)
                    .Execute();

                Assert.Equal("A", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT status FROM vc_probe WHERE id = 1")));
                Assert.Equal("zz", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT secret FROM vc_probe WHERE id = 1")));
                Assert.Equal(500, Convert.ToInt32(
                    db.Ado.ExecuteScalar("SELECT amount FROM vc_probe WHERE id = 1")));
            }
        }

        /// <summary>C4：Upsert 插入分支。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void C4_Upsert插入()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.Upsert<VcProbe>()
                    .Values(new VcProbe
                    {
                        Id = 1,
                        Status = VcStatus.Closed,
                        Secret = "abc",
                        Amount = 1.23m,
                        Name = "u",
                    })
                    .Execute();

                Assert.Equal("C", Convert.ToString(
                    db.Ado.ExecuteScalar("SELECT status FROM vc_probe WHERE id = 1")));
            }
        }

        /// <summary>C8：写 null → 绑 NULL，转换器不被调用。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void C8_写null不调转换器()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                Prepare(db);

                db.InsertInto<VcProbe>().Values(new VcProbe
                {
                    Id = 1,
                    Status = VcStatus.Active,
                    OptionalStatus = null,
                    Secret = null,
                    Name = "n",
                }).Execute();

                // ★ Ado.ExecuteScalar 的约定是"NULL 时返回 null"（不是 DBNull）——
                //   见它的 XML 注释。用 IsNull 判定，避免依赖驱动的 DBNull 形态。
                Assert.Null(db.Ado.ExecuteScalar(
                    "SELECT opt_status FROM vc_probe WHERE id = 1"));

                Assert.Null(db.Ado.ExecuteScalar(
                    "SELECT secret FROM vc_probe WHERE id = 1"));
            }
        }
    }

    /// <summary>
    /// <b>F 组：异常</b>。转换器抛的异常要原样冒出，不被包装成"参数绑定失败"。
    /// </summary>
    public class F_ErrorTests : VcTestBase
    {
        /// <summary>F1：ToProvider 抛 → 原样冒出。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void F1_ToProvider抛异常()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_boom");
                db.Ado.ExecuteSql("CREATE TABLE vc_boom (id INTEGER PRIMARY KEY, s TEXT)");

                BoomException ex = Assert.Throws<BoomException>(delegate
                {
                    db.InsertInto<BoomProbe>().Values(new BoomProbe { Id = 1, S = "x" }).Execute();
                });

                Assert.Contains("写方向故意炸", ex.Message);
            }
        }

        /// <summary>F2：ToModel 抛 → 原样冒出。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void F2_ToModel抛异常()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS vc_boom");
                db.Ado.ExecuteSql("CREATE TABLE vc_boom (id INTEGER PRIMARY KEY, s TEXT)");
                db.Ado.ExecuteSql("INSERT INTO vc_boom (id, s) VALUES (1, 'x')");

                BoomException ex = Assert.Throws<BoomException>(delegate
                {
                    db.From<BoomProbe>("b").ToList();
                });

                Assert.Contains("读方向故意炸", ex.Message);
            }
        }
    }

    public sealed class BoomException : Exception
    {
        public BoomException(string message) : base(message)
        {
        }
    }

    public sealed class BoomConverter : ValueConverter<string, string>
    {
        public BoomConverter()
            : base(
                v => { throw new BoomException("写方向故意炸"); },
                v => { throw new BoomException("读方向故意炸"); })
        {
        }
    }

    [Table("vc_boom")]
    public class BoomProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "s")]
        [ValueConverter(typeof(BoomConverter))]
        public string S { get; set; }
    }
}
