using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.Oracle;
using Xunit;

namespace WaahDBL.Dialect.Tests.Oracle
{
    /// <summary>
    /// <b>Oracle 的「限定名」在<b>每一个</b>出口都必须遵守同一条规则</b>（P47 遗留 / P49）。
    /// <para>
    /// <b>为什么需要这一组</b>：P47 修的是 <c>BulkInsert</c> 把 <c>schema + "." + table</c> <b>整体</b>
    /// 加引用符（渲染成 <c>"APP.Orders"</c>，Oracle 把引号里的整个串当成<b>一个表名</b> ⇒ ORA-00942）。
    /// 当时发现这段逻辑在<b>四个地方</b>各写了一遍，其中一份写错。修完之后真正的风险不是"又写错一份"，
    /// 而是<b>新加一个出口时没人知道有这条规则</b> —— 所以这里把「所有出口」列成一张清单逐个断言：
    /// 改任一出口、或新增一个出口忘了守规矩，这一组会立刻指出是哪一个。
    /// </para>
    /// <para>
    /// <b>两种模式都要断言</b>：折叠（<c>"SCHEMA_t"</c> 单标识符）与非折叠（<c>"SCHEMA"."t"</c> 两段）。
    /// 真库默认只跑折叠模式（夹具妥协，见 <c>RealDbTargets</c>），非折叠那条路的真库证据在
    /// <c>56-NonFoldedSchema/01-OracleNonFoldedTests</c>；本文件是它的**离线孪生**：
    /// 不需要 Oracle 实例也能跑，因此在没有真库的环境里也能守住这条不变式。
    /// </para>
    /// <para>
    /// ⚠️ <b>不在清单里的一项</b>：<c>IBulkInsertDialect.BulkInsert</c>（批量插入的原生通道）——
    /// 它要一条真连接才能观察拼出来的 SQL，所以只由真库用例覆盖。
    /// </para>
    /// </summary>
    public class OracleQualifiedNameConsumersTests
    {
        private const string Schema = "SQLSHARPTEST";
        private const string Table = "nonfold_probe";

        /// <summary>被测实体（大写 schema = Oracle 里真实存在的那个）。</summary>
        [Table(Table, Schema = Schema)]
        public class NonFoldProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public long Id { get; set; }

            [Column(Name = "name", Length = 50)]
            public string Name { get; set; }

            [Column(Name = "qty", Precision = 18, Scale = 6)]
            public decimal Qty { get; set; }
        }

        private static WaahDBLContext CreateContext(bool collapseSchema)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new OracleDialect { CollapseSchemaIntoTablename = collapseSchema };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 逐个出口取渲染结果：键 = 出口名，值 = SQL 文本。**新增出口就往这里加一行**。
        /// </summary>
        private static Dictionary<string, string> RenderAll(WaahDBLContext db)
        {
            OracleDialect dialect = (OracleDialect)db.Dialect;
            TableInfo tableInfo = MetadataCache.Get(typeof(NonFoldProbe));

            List<ColumnInfo> keys = new List<ColumnInfo>();
            List<ColumnInfo> setColumns = new List<ColumnInfo>();
            for (int i = 0; i < tableInfo.Columns.Count; i++)
            {
                ColumnInfo column = tableInfo.Columns[i];
                if (string.Equals(column.ColumnName, "id", StringComparison.Ordinal))
                {
                    keys.Add(column);
                }
                else if (string.Equals(column.ColumnName, "qty", StringComparison.Ordinal))
                {
                    setColumns.Add(column);
                }
            }

            Dictionary<string, string> rendered = new Dictionary<string, string>(StringComparer.Ordinal);

            // ① 渲染器：SELECT
            rendered["SELECT"] = db.From<NonFoldProbe>().ToRendered().Sql;

            // ② 渲染器：单行 INSERT / UPDATE / DELETE
            rendered["INSERT"] = db.InsertInto<NonFoldProbe>()
                .Values(new NonFoldProbe { Id = 1, Name = "x", Qty = 1m })
                .ToRendered().Sql;

            rendered["UPDATE"] = db.Update<NonFoldProbe>()
                .Set(x => x.Name, "x")
                .Where(x => x.Id == 1)
                .ToRendered().Sql;

            rendered["DELETE"] = db.Delete<NonFoldProbe>()
                .Where(x => x.Id == 1)
                .ToRendered().Sql;

            // ③ 渲染器：UPSERT（Oracle 是 MERGE INTO）
            rendered["UPSERT"] = db.Upsert<NonFoldProbe>()
                .Values(new NonFoldProbe { Id = 1, Name = "x", Qty = 1m })
                .ToRendered().Sql;

            // ④ 方言：TRUNCATE
            rendered["TRUNCATE"] = ((ITruncateDialect)dialect).RenderTruncate(Schema, Table, false);

            // ⑤ 方言：L3 批量（临时表 + 单次落目标）
            rendered["L3-UPDATE"] = ((IUpdateDeleteBulkDialect)dialect)
                .RenderUpdateFromStaging(Schema, Table, "stg_probe", keys, setColumns).Sql;

            rendered["L3-DELETE"] = ((IUpdateDeleteBulkDialect)dialect)
                .RenderDeleteFromStaging(Schema, Table, "stg_probe", keys).Sql;

            return rendered;
        }

        /// <summary>
        /// <b>不折叠：每个出口都必须是两段各加引用符</b> —— <c>"SQLSHARPTEST"."nonfold_probe"</c>。
        /// <para>
        /// 判据用「整体加引号的形态<b>不存在</b>」而不是只查正确形态存在：
        /// 只查前者的话，<c>"SQLSHARPTEST"."nonfold_probe"</c> 里恰好含有 <c>"nonfold_probe"</c> 这类
        /// 子串会让断言假绿（P-07 的经典形态）。
        /// </para>
        /// </summary>
        [Fact]
        public void 不折叠_每个出口都渲染成两段限定名()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                foreach (KeyValuePair<string, string> pair in RenderAll(db))
                {
                    Assert.Contains("\"" + Schema + "\".\"" + Table + "\"", pair.Value);
                    Assert.DoesNotContain("\"" + Schema + "." + Table + "\"", pair.Value);
                }
            }
        }

        /// <summary>
        /// <b>折叠：每个出口都必须是单标识符</b> —— <c>"SQLSHARPTEST_nonfold_probe"</c>
        /// （schema 并进表名，中间<b>没有</b>点，也不允许出现两段形态）。
        /// </summary>
        [Fact]
        public void 折叠_每个出口都渲染成单标识符()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                foreach (KeyValuePair<string, string> pair in RenderAll(db))
                {
                    Assert.Contains("\"" + Schema + "_" + Table + "\"", pair.Value);
                    Assert.DoesNotContain("\"" + Schema + "\".", pair.Value);
                }
            }
        }

        /// <summary>
        /// <b>两个模式必须真的不同</b>——防止「开关根本没接上」这种假绿：
        /// 若某个出口忽略了折叠开关，上面两条里必有一条会过、另一条不会，但只有把
        /// 「同一出口两种形态互不相同」写出来，才能把「两个都渲染成一样」也抓住。
        /// </summary>
        [Fact]
        public void 两个模式对同一出口必须给出不同文本()
        {
            Dictionary<string, string> folded;
            Dictionary<string, string> flat;

            using (WaahDBLContext db = CreateContext(true))
            {
                folded = RenderAll(db);
            }

            using (WaahDBLContext db = CreateContext(false))
            {
                flat = RenderAll(db);
            }

            Assert.Equal(folded.Count, flat.Count);

            foreach (KeyValuePair<string, string> pair in folded)
            {
                Assert.True(flat.ContainsKey(pair.Key), "非折叠侧缺少出口：" + pair.Key);
                Assert.NotEqual(pair.Value, flat[pair.Key]);
            }
        }
    }
}
