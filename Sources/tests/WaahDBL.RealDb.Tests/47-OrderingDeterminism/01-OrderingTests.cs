using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.OrderingDeterminism
{
    /// <summary>
    /// 排序确定性载体：<c>waahdbltest.smoke_ord</c>（一个可空整数列 + 一个可空字符串列）。
    /// <para>
    /// 整数列专门用来<b>隔离 NULL 排位</b>（没有 collation 干扰）；
    /// 字符串列留给「排序仍随 collation 变」的文档性说明，不在这里断言。
    /// </para>
    /// </summary>
    [Table("smoke_ord", Schema = RealDbTargets.TestSchema)]
    public class SmokeOrdRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>可空整数列。</summary>
        [Column(Name = "n")]
        public int? N { get; set; }

        /// <summary>可空字符串列。</summary>
        [Column(Name = "s")]
        public string S { get; set; }
    }

    /// <summary>
    /// <b>默认排序的 NULL 排位与 C# 一致</b>（D188）。
    /// <para>
    /// 修复前真库实测：<c>ORDER BY n</c> 的 NULL 位置 ——
    /// SQL Server / MySQL / SQLite 在<b>最前</b>，<b>PostgreSQL / Oracle 在最后</b>。
    /// 同一句 <c>OrderBy</c> 在五家给出不同行序；分页（<c>Skip/Take</c>）下就是漏行/重行，
    /// 而且没有任何异常或提示。
    /// </para>
    /// <para>
    /// 修法只在「方言把 NULL 当最大值」时补 <c>NULLS FIRST/LAST</c>，另三家的 SQL 逐字节不变。
    /// 本组用例断言的是<b>五家返回同一个 id 序列</b> —— 这是分页正确性的前提。
    /// </para>
    /// </summary>
    /// <remarks>
    /// ★ <b>必须挂 <see cref="ScratchCollection.Name"/></b>：本类与
    /// <c>OrderByExpressionKeyTests</c>（43-OrderByExpressions）用的是<b>同一张</b>
    /// <c>waahdbltest.smoke_ord</c>，两边都「先 DROP 再 CREATE + 灌种子」。
    /// 那个类挂了集合、本类此前没挂 ⇒ 两者并行时互拆台，表现为
    /// 「表不存在」或「分页第二页与全集不一致」这类与断言无关的偶发红
    /// （D192 期间实测：单跑两个类都绿、一起跑必红，且每次红的用例不同）。
    /// </remarks>
    [Collection(ScratchCollection.Name)]
    public class OrderingDeterminismTests
    {
        private const string TableName = "smoke_ord";

        /// <summary>
        /// 升序：C# 的 <c>Comparer&lt;int?&gt;.Default</c> 把 <c>null</c> 排在最小 ⇒
        /// 两行 NULL（id 2、4）在最前，随后 1(n=1)、5(n=2)、3(n=3)。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 升序_NULL在最前(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                string order = Ids(db, true);

                Assert.True(order == "2,4,1,5,3",
                    RealDbTargets.DisplayName(engine) + "：ORDER BY n（升序）期望 2,4,1,5,3（NULL 最前），实得 " + order + "。");
            });
        }

        /// <summary>降序：反转后 NULL 落在最后，其余从大到小。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 降序_NULL在最后(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                string order = Ids(db, false);

                Assert.True(order == "3,5,1,2,4",
                    RealDbTargets.DisplayName(engine) + "：ORDER BY n DESC 期望 3,5,1,2,4（NULL 最后），实得 " + order + "。");
            });
        }

        /// <summary>
        /// <b>分页</b>：按可空列升序分两页取，两页拼起来必须恰好是全集 ——
        /// 修复前 PG/Oracle 的 NULL 在后，第 1 页会拿到 1/2/3 而第 2 页是 NULL 两行，
        /// 看起来也「没丢」，但只要数据里有 NULL 且页大小跨过边界，就会漏行/重行。
        /// 这里用 <c>Skip(2)</c> 直接验证第二页。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 分页_第二页与全集一致(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                StringBuilder sb = new StringBuilder();
                List<SmokeOrdRow> rows = db.From<SmokeOrdRow>()
                    .Select(x => x)
                    .OrderBy<SmokeOrdRow>(x => new object[] { x.N })
                    .Skip(2)
                    .Take(3)
                    .ToList();

                for (int i = 0; i < rows.Count; i++)
                {
                    sb.Append(rows[i].Id).Append(',');
                }

                Assert.True(sb.ToString() == "1,5,3,",
                    RealDbTargets.DisplayName(engine) + "：第二页（跳过前两个 NULL）期望 1,5,3，实得 " + sb);
            });
        }

        private static string Ids(WaahDBLContext db, bool ascending)
        {
            List<SmokeOrdRow> rows = ascending
                ? db.From<SmokeOrdRow>().Select(x => x).OrderBy<SmokeOrdRow>(x => new object[] { x.N }).ToList()
                : db.From<SmokeOrdRow>().Select(x => x).OrderBy<SmokeOrdRow>(x => new object[] { x.N.Desc() }).ToList();

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < rows.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                sb.Append(rows[i].Id);
            }

            return sb.ToString();
        }

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    db.InsertInto<SmokeOrdRow>().Values(new List<SmokeOrdRow>
                    {
                        new SmokeOrdRow { Id = 1, N = 1, S = "b" },
                        new SmokeOrdRow { Id = 2, N = null, S = null },
                        new SmokeOrdRow { Id = 3, N = 3, S = "a" },
                        new SmokeOrdRow { Id = 4, N = null, S = null },
                        new SmokeOrdRow { Id = 5, N = 2, S = "c" }
                    }).Execute();

                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
            }
            catch
            {
                // 表本来就不存在 —— 清理阶段不关心原因。
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [n] int NULL, [s] nvarchar(20) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `n` int NULL, `s` varchar(20) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"n\" NUMBER(10) NULL, \"s\" VARCHAR2(20) NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"n\" INTEGER NULL, \"s\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"n\" int NULL, \"s\" varchar(20) NULL)";
            }
        }
    }
}
