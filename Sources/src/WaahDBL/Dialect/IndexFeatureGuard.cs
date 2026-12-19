using WaahDBL.Ddl;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 索引的方言专属特征门禁（D383）：<see cref="DdlIndex.Method"/> 与
    /// <see cref="DdlIndex.Clustered"/>。
    /// <para>
    /// 为什么单独一个类而不是散在五个渲染器里：这两项各自只有一家兑现
    /// （方法 → PostgreSQL、聚簇 → SQL Server），其余四家要给出同一份判据 + 同一套报文。
    /// 写在渲染器里就是四份近似代码，其中一份漏判的后果是：渲染器静默忽略该属性，
    /// 索引照建、语句成功，但形态不是调用方要的那个（PG 的 <c>USING gin</c> 被吃掉就是普通 B 树、
    /// SS 的 <c>CLUSTERED</c> 被吃掉就是非聚簇）。
    /// </para>
    /// <para>
    /// 调用方式：每个方言在自己的建索引拼装开头调一次
    /// <see cref="Validate"/>，把自己支持的那两项传 true。
    /// </para>
    /// </summary>
    public static class IndexFeatureGuard
    {
        /// <summary>
        /// 校验 <see cref="DdlIndex.Method"/> / <see cref="DdlIndex.Clustered"/> 在当前方言是否可兑现。
        /// </summary>
        /// <param name="dialect">当前方言（只用于报文）。</param>
        /// <param name="index">索引定义。</param>
        /// <param name="supportsMethod">本方言是否支持 <c>USING &lt;方法&gt;</c>（只有 PostgreSQL）。</param>
        /// <param name="supportsClustered">本方言是否支持聚簇 / 非聚簇（只有 SQL Server）。</param>
        /// <exception cref="WaahDBL.NotSupportedException">给了本方言兑现不了的属性。</exception>
        public static void Validate(
            IDialect dialect, DdlIndex index, bool supportsMethod, bool supportsClustered)
        {
            if (!supportsMethod && !string.IsNullOrEmpty(index.Method))
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 " + dialect.Name + " 不支持指定索引方法（索引 \"" + index.Name
                    + "\" 的 Method = \"" + index.Method + "\"）。" + MethodReason(dialect.Name),
                    "DDL.INDEX",
                    dialect.Name,
                    null);
            }

            if (!supportsClustered && index.Clustered.HasValue)
            {
                throw new WaahDBL.NotSupportedException(
                    "方言 " + dialect.Name + " 不支持指定聚簇 / 非聚簇（索引 \"" + index.Name
                    + "\" 的 Clustered = " + (index.Clustered.Value ? "true" : "false") + "）。"
                    + ClusteredReason(dialect.Name),
                    "DDL.INDEX",
                    dialect.Name,
                    null);
            }
        }

        /// <summary>每种方言「为什么没有索引方法」的准确理由（报文是构建期否决唯一能给的线索）。</summary>
        private static string MethodReason(string dialectName)
        {
            switch (dialectName)
            {
                case "MySql":
                    return "MySQL 的 CREATE INDEX … USING HASH 语法会被接受但 InnoDB 静默忽略"
                        + "（只支持 BTREE，真库实测语句成功、索引建成、方法不是 HASH）——"
                        + "静默忽略等于建出另一条索引，本库不降级。要 HASH 请用 MEMORY 引擎的表。";

                case "Oracle":
                    return "Oracle 的 BITMAP 是另一条语句（CREATE BITMAP INDEX）、"
                        + "IOT 是表的组织方式，都不是同一个 CREATE INDEX 的方法参数。"
                        + "需要位图索引请用 db.Ado 发 CREATE BITMAP INDEX 原句。";

                case "SqlServer":
                    return "SQL Server 只有聚簇 / 非聚簇之分（用 Clustered 表达），"
                        + "没有可插拔的索引访问方法。需要列存储请用 db.Ado 发 CREATE COLUMNSTORE INDEX。";

                case "Sqlite":
                    return "SQLite 只有 B 树索引，没有访问方法可选。";

                default:
                    return "该方言没有可选的索引访问方法。";
            }
        }

        /// <summary>每种方言「为什么没有聚簇控制」的准确理由。</summary>
        private static string ClusteredReason(string dialectName)
        {
            switch (dialectName)
            {
                case "MySql":
                    return "MySQL 的聚簇性由「是不是主键」决定（InnoDB 每张表只有一个聚簇索引，"
                        + "就是主键），不能对普通索引单独声明。要调整请改主键定义。";

                case "PostgreSql":
                    return "PostgreSQL 的 CLUSTER 是一次性重排表的维护命令，不是索引属性 ——"
                        + "执行完就结束，后续插入不再保证聚簇顺序。把它当聚簇索引渲染是概念错位。"
                        + "需要按索引重排请用 db.Ado 发 CLUSTER 原句（且要知道它不会持续生效）。";

                case "Oracle":
                    return "Oracle 的聚簇是表的组织方式（索引组织表 IOT / cluster），"
                        + "不是索引上的属性。需要 IOT 请在建表时用 db.Ado 发 CREATE TABLE … ORGANIZATION INDEX。";

                case "Sqlite":
                    return "SQLite 的表按 rowid 组织、所有索引都是 B 树，没有聚簇索引这一形态。";

                default:
                    return "该方言没有聚簇索引这一属性。";
            }
        }
    }
}
