using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Providers.MySql
{
    /// <summary>MySQL 的临时表实现（<c>CREATE TEMPORARY TABLE</c>，必须带库名）。</summary>
    public sealed partial class MySqlDialect : ITempTableDialect, ITempTableAsyncDialect
    {
        /// <summary>
        /// <c>CREATE TEMPORARY TABLE</c> <b>不</b>隐式提交（实测：事务里建表后回滚，用户数据仍在）。
        /// </summary>
        bool ITempTableDialect.TempTableDdlImplicitCommit
        {
            get { return false; }
        }

        /// <summary>MySQL 的 <c>AUTO_INCREMENT</c> 允许显式插值，无需包裹。</summary>
        bool ITempTableDialect.NeedsIdentityInsertWrap
        {
            get { return false; }
        }

        string ITempTableDialect.MapTempTableName(string logicalName)
        {
            return logicalName;
        }

        /// <summary>
        /// 返回实体 schema：MySQL 的临时表属于「当前库」，本项目连接串不设默认库
        /// （一律用全限定名访问）⇒ 不带库名会直接 <c>No database selected</c>。
        /// </summary>
        string ITempTableDialect.MapTempTableSchema(string entitySchema)
        {
            if (string.IsNullOrEmpty(entitySchema))
            {
                throw new NotSupportedException(
                    "MySQL 的临时表必须带库名（连接串未指定默认库），"
                    + "而实体 " + "没有声明 [Table(Schema = \"…\")]。"
                    + "两条出路：① 给实体加 [Table(\"表名\", Schema = \"库名\")]；"
                    + "② 在连接串里指定 Database=…（但本项目约定一律全限定名，推荐 ①）。",
                    "临时表",
                    "MySql",
                    null);
            }

            return entitySchema;
        }

        string ITempTableDialect.FormatTempTableRef(string mappedName, string schema)
        {
            return FormatRef(mappedName, schema);
        }

        /// <summary>
        /// 表引用（显式接口实现之间不能互调，故抽一个私有方法共用）。
        /// <para>
        /// ★ <b>这里<b>有意不</b>走 <see cref="QualifiedTableName.Render"/></b>（P49）：
        /// 临时表的 schema 是<b>库名</b>（<c>MapTempTableSchema</c> 直接把实体的 schema 当库名用），
        /// 而临时表<b>不该参与</b>「schema 并进表名」的单库折叠 —— 折叠后名字会变成
        /// <c>`库名_TMP_X`</c>，与建表时<b>不折叠</b>的 <c>`库名`.`TMP_X`</c> 对不上
        /// （MySQL 的 TEMPORARY 表建在「当前库」，名字里再带库名前缀只会变成另一个表名）。
        /// 建表与引用必须用同一套写法，所以两处都留在这个方法里。
        /// </para>
        /// </summary>
        private string FormatRef(string mappedName, string schema)
        {
            return string.IsNullOrEmpty(schema)
                ? QuoteIdentifier(mappedName)
                : QuoteIdentifier(schema) + "." + QuoteIdentifier(mappedName);
        }

        /// <summary>建表：<c>CREATE TEMPORARY TABLE `db`.`t` (… AUTO_INCREMENT …)</c>。</summary>
        string ITempTableDialect.RenderCreateTempTable(
            string mappedName, string schema, IReadOnlyList<ColumnInfo> columns,
            IList<IList<ColumnInfo>> uniqueConstraints)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("CREATE TEMPORARY TABLE ").Append(FormatRef(mappedName, schema)).Append(" (");

            for (int i = 0; i < columns.Count; i++)
            {
                ColumnInfo column = columns[i];
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(column.ColumnName))
                  .Append(' ').Append(RenderColumnType(column));

                if (column.IsIdentity)
                {
                    sb.Append(" AUTO_INCREMENT");
                }
            }

            List<ColumnInfo> keys = PrimaryKeys(columns);
            if (keys.Count > 0)
            {
                sb.Append(", PRIMARY KEY (");
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }

                    sb.Append(QuoteIdentifier(keys[i].ColumnName));
                }

                sb.Append(')');
            }

            AppendUniqueConstraints(sb, uniqueConstraints);
            sb.Append(')');
            return sb.ToString();
        }

        /// <summary>
        /// 追加表级唯一约束（匿名）。
        /// <para>
        /// 不能省：<c>ON DUPLICATE KEY UPDATE</c> 靠<b>唯一索引</b>识别 duplicate ——
        /// 没有唯一键时它不会更新，而是<b>静默插入第二行</b>（不报错、数据错）。
        /// </para>
        /// </summary>
        private void AppendUniqueConstraints(StringBuilder sb, IList<IList<ColumnInfo>> uniqueConstraints)
        {
            if (uniqueConstraints == null)
            {
                return;
            }

            for (int i = 0; i < uniqueConstraints.Count; i++)
            {
                IList<ColumnInfo> group = uniqueConstraints[i];
                if (group == null || group.Count == 0)
                {
                    continue;
                }

                sb.Append(", UNIQUE (");
                for (int j = 0; j < group.Count; j++)
                {
                    if (j > 0)
                    {
                        sb.Append(", ");
                    }

                    sb.Append(QuoteIdentifier(group[j].ColumnName));
                }

                sb.Append(')');
            }
        }

        private static List<ColumnInfo> PrimaryKeys(IReadOnlyList<ColumnInfo> columns)
        {
            List<ColumnInfo> keys = new List<ColumnInfo>();
            for (int i = 0; i < columns.Count; i++)
            {
                if (columns[i].IsPrimary)
                {
                    keys.Add(columns[i]);
                }
            }

            return keys;
        }

        string ITempTableDialect.RenderCreateTempIndex(
            string mappedName, string schema, string indexName, IReadOnlyList<ColumnInfo> columns)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("CREATE INDEX ").Append(QuoteIdentifier(indexName))
              .Append(" ON ").Append(FormatRef(mappedName, schema)).Append(" (");

            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(QuoteIdentifier(columns[i].ColumnName));
            }

            sb.Append(')');
            return sb.ToString();
        }

        /// <summary>
        /// 幂等删除：<c>DROP TEMPORARY TABLE IF EXISTS</c>。
        /// <para>
        /// <b>必须带 <c>TEMPORARY</c> 关键字</b>：实测 <c>DROP TABLE</c>（不带）会<b>隐式提交</b>当前事务，
        /// 而 <c>DROP TEMPORARY TABLE</c> 不会。
        /// </para>
        /// </summary>
        string ITempTableDialect.RenderDropTempTable(string mappedName, string schema)
        {
            return "DROP TEMPORARY TABLE IF EXISTS " + FormatRef(mappedName, schema);
        }

        /// <summary>
        /// 探测临时表是否还在。MySQL 上这是<b>唯一</b>可靠的只读判据。
        /// <para>
        /// <b>为什么不能用常见的两种写法</b>（真库实测，<c>_probe/MySqlExistsProbe</c>）：
        /// <list type="bullet">
        /// <item><c>information_schema.tables</c> —— 临时表<b>根本不出现</b>在该视图里（实测查得 0 行），
        /// 所以它只能告诉你「有没有同名实体表」，回答不了本问题；</item>
        /// <item><c>SELECT … FROM 表</c> —— 临时表存在时能跑通，但临时表被删掉、同名实体表还在时
        /// <b>照样跑通</b>（临时表遮蔽实体表，删了以后名字就落到实体表上）—— 恰好漏掉最危险的那一种。</item>
        /// </list>
        /// 而 <c>SHOW CREATE TABLE</c> 的输出首行是 <c>CREATE TEMPORARY TABLE …</c> 还是
        /// <c>CREATE TABLE …</c>，把两者区分得干干净净（实测同名并存的场景也正确）。
        /// </para>
        /// <para>
        /// 拿不到结论时（表根本不存在 ⇒ 1146）返回 <c>false</c>；其余故障也返回 <c>false</c> ——
        /// <b>「证明不了它还在」就等于「不敢用」</b>，宁可让上层拒绝执行，也不赌一把去查同名业务表。
        /// </para>
        /// </summary>
        bool ITempTableDialect.TempTableExists(DbConnection connection, string mappedName, string schema)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "SHOW CREATE TABLE " + FormatRef(mappedName, schema);

                try
                {
                    using (DbDataReader reader = command.ExecuteReader())
                    {
                        if (!reader.Read())
                        {
                            return false;
                        }

                        object ddl = reader.GetValue(1);
                        string text = ddl == null || ddl == DBNull.Value ? string.Empty : ddl.ToString();
                        return text.IndexOf("CREATE TEMPORARY TABLE", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
                catch (DbException)
                {
                    // 1146（表不存在）在此落地；其余异常同样按「证明不了」处理（fail-closed）。
                    return false;
                }
            }
        }
        async System.Threading.Tasks.Task<bool> ITempTableAsyncDialect.TempTableExistsAsync(
            DbConnection connection, string mappedName, string schema,
            System.Threading.CancellationToken cancellationToken)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "SHOW CREATE TABLE " + FormatRef(mappedName, schema);

                try
                {
                    using (DbDataReader reader =
                        await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            return false;
                        }

                        object ddl = reader.GetValue(1);
                        string text = ddl == null || ddl == DBNull.Value ? string.Empty : ddl.ToString();
                        return text.IndexOf("CREATE TEMPORARY TABLE", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
                catch (DbException)
                {
                    // 与同步版同一口径：1146（表不存在）与其它异常都按「证明不了」处理（fail-closed）。
                    return false;
                }
            }
        }
    }
}
