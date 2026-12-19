using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BulkInsert
{
    /// <summary>
    /// <b>批量插入在「不折叠 schema」时的限定名写法</b>（P47）。
    /// <para>
    /// <b>缺陷形态</b>：Oracle 的 <c>BulkInsert</c> 把 <c>schema + "." + table</c> 拼好后<b>整体</b>
    /// 过 <c>QuoteIdentifier</c>，渲染成 <c>INSERT INTO "SQLSHARPTEST.bulk_nofold"</c> ——
    /// Oracle 把引号里的整个串当成<b>一个表名</b>（引号里的点不是限定符）⇒ <c>ORA-00942</c>。
    /// 正确写法是两段各加引用符：<c>"SQLSHARPTEST"."bulk_nofold"</c>
    /// （渲染器 / <c>RenderTruncate</c> / L3 的 <c>RenderQualifiedTarget</c> 都是这么写的，
    /// 只有批量插入这一份漏了）。
    /// </para>
    /// <para>
    /// <b>为什么一直没被发现</b>：真库测试的 Oracle <b>一律折叠</b>
    /// （<see cref="RealDbTargets"/> 的注释解释了原因：<c>[Table]</c> 里的 schema 常量是小写，
    /// 不折叠会被当成另一个 schema）⇒ <b>非折叠分支从未在真库上执行过</b>。
    /// 本用例显式把折叠关掉，才第一次覆盖到那条路径；其余四个出口（TRUNCATE / 单行 DML / UPSERT /
    /// L3 批量）在 <c>56-NonFoldedSchema/01-OracleNonFoldedTests</c>（P49）。
    /// ★ 这里只管「批量插入」这一个出口，别在本文件里再堆别的。
    /// </para>
    /// <para>
    /// ★ 表名与 schema 都用引号安全的大小写（schema 大写、表名小写并在 DDL 里同样加引号），
    /// 避开「Oracle 未加引号标识符一律大写」这个与本缺陷无关的干扰。
    /// </para>
    /// </summary>
    public class SchemaQualifiedBulkTargetTests
    {
        private const string Table = "bulk_nofold";

        /// <summary>大写 schema = Oracle 里真实存在的那个（见 <see cref="RealDbTargets.OracleSchema"/>）。</summary>
        private const string Schema = RealDbTargets.OracleSchema;

        [Table(Table, Schema = Schema)]
        public class NoFoldRow
        {
            [Column(Name = "id")]
            public long Id { get; set; }

            [Column(Name = "name", Length = 50)]
            public string Name { get; set; }
        }

        private static void DropQuietly(WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql(
                    "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"SQLSHARPTEST\".\"" + Table + "\"';"
                    + " EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
            }
            catch
            {
                // 清理失败不掩盖原始异常。
            }
        }

        [RealDbFact(DbEngine.Oracle)]
        public void 不折叠schema时_批量插入用两段限定名()
        {
            // 不折叠：显式走夹具的非折叠工厂（P49）—— 默认那条对 Oracle 是折叠的，
            // 折叠会把 schema 并进表名，从而**绕过**这里要验证的「两段各加引用符」。
            using (WaahDBLContext db = RealDbTargets.CreateOracleContext())
            {
                DropQuietly(db);
                db.Ado.ExecuteSql(
                    "BEGIN EXECUTE IMMEDIATE 'CREATE TABLE \"" + Schema + "\".\"" + Table + "\" ("
                    + "\"id\" NUMBER(19) NOT NULL, \"name\" VARCHAR2(50) NOT NULL)';"
                    + " EXCEPTION WHEN OTHERS THEN IF SQLCODE != -955 THEN RAISE; END IF; END;");

                try
                {
                    db.InsertInto<NoFoldRow>()
                        .Values(new List<NoFoldRow>
                        {
                            new NoFoldRow { Id = 1, Name = "a" },
                            new NoFoldRow { Id = 2, Name = "b" }
                        })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });

                    // 读回也走同一条限定规则（渲染器那条一直是对的），所以这里能顺带验证两边一致。
                    Assert.Equal(2, db.From<NoFoldRow>().Count());
                }
                finally
                {
                    DropQuietly(db);
                }
            }
        }
    }
}
