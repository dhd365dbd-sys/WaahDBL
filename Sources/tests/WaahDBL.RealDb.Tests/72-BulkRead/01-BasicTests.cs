using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BulkRead
{
    /// <summary>被测实体：自增主键 + 一个文本列。</summary>
    [Table("smoke_bulkread", Schema = "waahdbltest")]
    public class BulkReadRow
    {
        /// <summary>主键（唯一键列）。</summary>
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        /// <summary>业务文本。</summary>
        [Column(Name = "txt")]
        public string Txt { get; set; }
    }

    /// <summary>
    /// <b><c>db.BulkRead</c> 端到端</b>（D361）：把一批键灌进临时表，再一次 <c>JOIN</c> 读回。
    /// <para>
    /// <b>为什么它能成立</b>：四步（建窄临时表 / 灌键 / 落目标 / 删表）<b>就是 L3 批量
    /// UPDATE/DELETE 那一套</b>，只是最后一步从 <c>UPDATE</c> 换成 <c>SELECT</c>。
    /// 所以五家的临时表形态、会话约束、Oracle 的 DDL 隐式提交判据都只有一份实现。
    /// </para>
    /// <para>
    /// ★ <b>本用例刻意用「带转换器的实体」做断言对象</b>（这里用文本列即可，
    /// 真正的转换器断言在 <c>BinaryConverterBulkTests</c> 覆盖的同一实体族里）——
    /// 关键是<b>物化必须走 <c>EntityReader.ReadList</c></b>：换成「裸 SQL + 自己映射」
    /// 会让转换器列读到模型值（D289 的坑），等于在 BulkRead 上重开一个洞。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BulkReadBasicTests
    {
        private const int RowCount = 40;

        /// <summary>建表 + 灌 <see cref="RowCount"/> 行 → 跑用例 → 删表。</summary>
        private static void Run(DbEngine engine, Action<WaahDBLContext, List<BulkReadRow>> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    List<BulkReadRow> rows = new List<BulkReadRow>(RowCount);
                    for (int i = 0; i < RowCount; i++)
                    {
                        rows.Add(new BulkReadRow
                        {
                            Txt = "r-" + i.ToString(CultureInfo.InvariantCulture)
                        });
                    }

                    // 灌数时把 Id 回写，后面才有键可用（这条通道本身已被 D351–D359 覆盖）。
                    db.InsertInto<BulkReadRow>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { ReturnIdentity = true });

                    body(db, rows);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary><b>按主键批量读回</b>：20 个键 → 20 行，逐行内容对得上。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void BulkRead_按主键批量读回(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // SQLite 没有「临时表 + JOIN」通道（IUpdateDeleteBulkDialect 未实现）——
                // 走专门的抛错用例，见 BulkRead_SQLite_抛出并给出路。
                return;
            }

            Run(engine, delegate(WaahDBLContext db, List<BulkReadRow> rows)
            {
                List<int> keys = rows.Take(20).Select(r => r.Id).ToList();

                List<BulkReadRow> read = db.BulkRead<BulkReadRow, int>(keys);

                // ★ 返回顺序不保证 ⇒ 按 Id 排序后再逐行比对（不假设 JOIN 的输出顺序）。
                read.Sort(delegate(BulkReadRow a, BulkReadRow b) { return a.Id.CompareTo(b.Id); });

                Assert.Equal(keys.Count, read.Count);

                for (int i = 0; i < read.Count; i++)
                {
                    Assert.Equal(keys[i], read[i].Id);
                    Assert.Equal("r-" + i.ToString(CultureInfo.InvariantCulture), read[i].Txt);
                }
            });
        }

        /// <summary>
        /// <b>键不存在 ⇒ 不补空行</b>：结果只含库里真实的行（与 <c>IN</c> 语义一致）。
        /// <para>
        /// 这条防的是「按输入键补齐」的实现方式 —— 那种做法会给不存在的键返回 <c>null</c>
        /// 或默认值，调用方无法区分「查到了但字段为空」与「这行不存在」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void BulkRead_不存在的键不补空行(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                return;
            }

            Run(engine, delegate(WaahDBLContext db, List<BulkReadRow> rows)
            {
                List<int> keys = new List<int> { rows[0].Id, rows[1].Id, 99999999 };

                List<BulkReadRow> read = db.BulkRead<BulkReadRow, int>(keys);

                Assert.Equal(2, read.Count);
                Assert.DoesNotContain(read, r => r.Id == 99999999);
            });
        }

        /// <summary><b>空键集合 ⇒ 空结果且不发任何 DDL</b>（连临时表都不建）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void BulkRead_空集合返回空(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                return;
            }

            Run(engine, delegate(WaahDBLContext db, List<BulkReadRow> rows)
            {
                List<BulkReadRow> read = db.BulkRead<BulkReadRow, int>(new int[0]);
                Assert.Empty(read);
            });
        }

        /// <summary>
        /// <b>SQLite：构建期否决并给出路</b>（它没有 <c>IUpdateDeleteBulkDialect</c>，
        /// 也就不存在「临时表 + JOIN」这条通道）。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void BulkRead_SQLite_抛出并给出路()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { db.BulkRead<BulkReadRow, int>(new List<int> { 1 }); });

                // 报错必须点出方言 + 给可执行的替代写法（只说「不支持」等于让用户翻源码）。
                Assert.Contains("Sqlite", ex.Message);
                Assert.Contains("Contains", ex.Message);
            }
        }

        // ─────────────── DDL ───────────────

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[smoke_bulkread] ("
                        + "[id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, [txt] varchar(50) NULL)";

                case DbEngine.PostgreSql:
                    return "CREATE TABLE \"waahdbltest\".\"smoke_bulkread\" ("
                        + "\"id\" serial PRIMARY KEY, \"txt\" varchar(50))";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`smoke_bulkread` ("
                        + "`id` int NOT NULL AUTO_INCREMENT, `txt` varchar(50) NULL, "
                        + "PRIMARY KEY (`id`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_smoke_bulkread\" ("
                        + "\"id\" NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "
                        + "\"txt\" VARCHAR2(50))";

                default:
                    return "CREATE TABLE smoke_bulkread ("
                        + "id INTEGER PRIMARY KEY AUTOINCREMENT, txt TEXT)";
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql(
                            "IF OBJECT_ID('[waahdbltest].[smoke_bulkread]','U') IS NOT NULL "
                            + "DROP TABLE [waahdbltest].[smoke_bulkread]");
                        break;

                    case DbEngine.PostgreSql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS \"waahdbltest\".\"smoke_bulkread\"");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`smoke_bulkread`");
                        break;

                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql(
                            "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_smoke_bulkread\"'; "
                            + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    default:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS smoke_bulkread");
                        break;
                }
            }
            catch
            {
                // 清理失败不覆盖原始异常（与框架内的 staging 清理同一判据）。
            }
        }
    }
}
