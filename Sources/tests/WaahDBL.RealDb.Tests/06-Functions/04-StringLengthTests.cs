using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// 长度真库用例用的表：<c>waahdbltest.smoke_len</c>（Oracle / SQLite 折叠成 <c>waahdbltest_smoke_len</c>）。
    /// <para>
    /// 命名带 <c>smoke</c> 前缀是<b>硬要求</b>：库指纹用例会统计「业务表数」，
    /// 瞬态表不带这个前缀会被数进去，造成「单跑绿、全量偶发红」。
    /// </para>
    /// </summary>
    [Table("smoke_len", Schema = RealDbTargets.TestSchema)]
    public class SmokeLenRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>被测文本（第 2 行<b>带两个尾随空格</b>，专门用来钉 LEN 的定义差异）。</summary>
        [Column(Name = "txt", Length = 50)]
        public string Txt { get; set; }
    }

    /// <summary>
    /// <c>smoke_len</c> 的<b>串行集合</b>（D374 补）：<see cref="StringLengthRealDbTests"/> 与
    /// <see cref="LpadRpadValueTests"/> 都走同一个 <c>Run</c>「先 DROP 再 CREATE」这张表，
    /// 不串行就会一边 DROP 一边查 —— 报出来的是「表不存在」，与实现无关
    /// （实测：并行时 SQL Server `Invalid object name` / MySQL `Table doesn't exist` /
    /// PG `23505 pg_type_typname_nsp_index`）。
    /// </summary>
    [CollectionDefinition(SmokeLenCollection.Name)]
    public sealed class SmokeLenCollection
    {
        /// <summary>集合名（常量，避免写错一个字符就静默失去串行保证）。</summary>
        public const string Name = "smoke-len-table";
    }

    /// <summary>
    /// <b><c>x.Col.Length</c> 自动翻译成各家长度函数</b>（V81e）。
    /// <para>
    /// <b>为什么不能写死 <c>LEN</c></b>：五家里<b>只有 SQL Server 叫 LEN</b>，
    /// 其余是 <c>LENGTH</c>，而 MySQL 的 <c>LENGTH</c> 按<b>字节</b>数（中文大 3 倍），
    /// 所以本库在 MySQL 上用 <c>CHAR_LENGTH</c>。这条用例在五家真库上把结果钉住。
    /// </para>
    /// <para>
    /// <b>★ 曾经是一条「不可消除的语义差异」，D208 起被消除了</b>：SQL Server 的 <c>LEN</c>
    /// <b>不数尾随空格</b>（<c>LEN('ab  ')</c> = <b>2</b>），其余四家是 <b>4</b>。
    /// 这不是「LEN 与 LENGTH 的写法差异」，而是<b>同一个语义在不同库给出不同值</b>——
    /// 金样测试永远发现不了（文本各自合法），只有真库对值才能看见。
    /// </para>
    /// <para>
    /// 修法：SQL Server 渲染成 <c>(LEN(x + '|') - 1)</c> —— 接一个哨兵字符让尾随空格不再是「尾部」，
    /// 再减掉哨兵本身；<c>NULL + '|'</c> 仍是 <c>NULL</c>，NULL 语义不变。
    /// 这条用例现在钉的是<b>五家一致</b>：<c>'ab  '</c> 一律得 4。
    /// （本文件此前刻意把「SS=2、其余=4」钉死，正是为了让「想统一的人先在这里红」——D208 就是那个人。）
    /// </para>
    /// </summary>
    [Collection(SmokeLenCollection.Name)]
    public class StringLengthRealDbTests
    {
        private const string TableName = "smoke_len";

        /// <summary>建表 + 两行种子 → 跑用例 → 删表（删表在 finally，用例失败也不留垃圾）。</summary>
        internal static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SmokeLenRow>().Values(new List<SmokeLenRow>
                    {
                        new SmokeLenRow { Id = 1, Txt = "abcdef" },
                        new SmokeLenRow { Id = 2, Txt = "ab  " }     // 两个尾随空格
                    }).Execute();

                    Assert.Equal(2L, db.From<SmokeLenRow>("c").Count());

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        /// <summary>
        /// <b><c>.Length</c> 真的下推成 SQL 长度函数并返回正确字符数</b>（无尾随空格的那行）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 列Length_五库都返回字符数(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                int length = db.From<SmokeLenRow>("c")
                    .Where(x => x.Id == 1)
                    .Select(x => new { N = x.Txt.Length })
                    .Single()
                    .N;

                Assert.Equal(6, length);
            });
        }

        /// <summary>
        /// <b>尾随空格：五家一律 4</b>（D208 统一之后）。
        /// <para>
        /// 同时断言「C# 侧读回来也是 4」——两句话一起看才说明白：
        /// 数据从来都在，此前是 SQL Server 的 <c>LEN</c> 没数它们。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 列Length_尾随空格五家一致(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                SmokeLenRow row = db.From<SmokeLenRow>("c")
                    .Where(x => x.Id == 2)
                    .Select(x => x)
                    .Single();

                // ① 数据本身是 4 个字符（五家一致）—— 说明空格确实存在库里
                Assert.Equal(4, row.Txt.Length);

                // ② SQL 侧的长度函数：D208 之后五家都是 4
                int sqlLength = db.From<SmokeLenRow>("c")
                    .Where(x => x.Id == 2)
                    .Select(x => new { N = x.Txt.Length })
                    .Single()
                    .N;

                Assert.Equal(4, sqlLength);
            });
        }

        /// <summary>
        /// <b>谓词里也走 SQL 长度函数</b>：<c>x.Txt.Length == 6</c> 必须筛出那一行
        /// （若被当常量求值/退化成别的形态，这里会筛出 0 行或 2 行）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 列Length_在Where里筛选(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                long hits = db.From<SmokeLenRow>("c")
                    .Where(x => x.Txt.Length == 6)
                    .Count();

                Assert.Equal(1L, hits);

                // 反向：'ab  ' 的长度是 4 —— 五家都该命中，且「长度 2」五家都该 0 行。
                // （D208 之前 SQL Server 会在这里给 1，那是 LEN 少算尾随空格造成的假命中。）
                long fourHits = db.From<SmokeLenRow>("c")
                    .Where(x => x.Txt.Length == 4)
                    .Count();

                Assert.Equal(1L, fourHits);

                long twoHits = db.From<SmokeLenRow>("c")
                    .Where(x => x.Txt.Length == 2)
                    .Count();

                Assert.Equal(0L, twoHits);
            });
        }

        // ───────────────────── 脚手架 ─────────────────────

        internal static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "] ([id] int NOT NULL PRIMARY KEY,"
                        + " [txt] nvarchar(50) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "` (`id` int NOT NULL PRIMARY KEY,"
                        + " `txt` varchar(50) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"txt\" VARCHAR2(50))";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"txt\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"txt\" varchar(50) NULL)";
            }
        }

        internal static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                switch (engine)
                {
                    case DbEngine.Oracle:
                        db.Ado.ExecuteSql("BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + TableName + "\"'; "
                            + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
                        break;

                    case DbEngine.SqlServer:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS [waahdbltest].[" + TableName + "]");
                        break;

                    case DbEngine.MySql:
                        db.Ado.ExecuteSql("DROP TABLE IF EXISTS `waahdbltest`.`" + TableName + "`");
                        break;

                    default:
                        db.Ado.ExecuteSql(engine == DbEngine.Sqlite
                            ? "DROP TABLE IF EXISTS \"waahdbltest_" + TableName + "\""
                            : "DROP TABLE IF EXISTS \"waahdbltest\".\"" + TableName + "\"");
                        break;
                }
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定。
            }
        }
    }
}
