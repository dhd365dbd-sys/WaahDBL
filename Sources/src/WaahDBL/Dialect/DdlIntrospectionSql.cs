using System.Collections.Generic;
using System.Text;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 表结构读取 SQL 的公共片段（D365）—— 只做「参数化的 IN 列表」这一件方言中立的事。
    /// <para>
    /// 表名一律走参数，<b>不拼字面量</b>：名字来自调用方，拼进去就要自己负责转义；
    /// 参数化让五方言共用同一套规则。
    /// </para>
    /// </summary>
    public static class DdlIntrospectionSql
    {
        /// <summary>把 schema 参数加进参数列表（值可为 null，SQL 侧用 <c>COALESCE</c> 回落默认 schema）。</summary>
        /// <param name="prefix">方言参数前缀（<c>@</c> / <c>:</c>）。</param>
        /// <param name="schema">物理 schema，可为 null。</param>
        /// <param name="parameters">目标参数列表。</param>
        /// <returns>参数名（含前缀）。</returns>
        public static string AddSchemaParameter(string prefix, string schema, IList<ParameterSpec> parameters)
        {
            string name = prefix + "ddl_schema";
            parameters.Add(ParameterSpec.Input(name, schema, System.Data.DbType.String));
            return name;
        }

        /// <summary>把单个表名参数加进参数列表（D366，存在性查询用）。</summary>
        /// <param name="prefix">方言参数前缀（<c>@</c> / <c>:</c>）。</param>
        /// <param name="table">物理表名。</param>
        /// <param name="parameters">目标参数列表。</param>
        /// <returns>参数名（含前缀）。</returns>
        public static string AddTableParameter(string prefix, string table, IList<ParameterSpec> parameters)
        {
            string name = prefix + "ddl_table";
            parameters.Add(ParameterSpec.Input(name, table, System.Data.DbType.String));
            return name;
        }

        /// <summary>
        /// 追加 <c>AND &lt;column&gt; IN (@p0, @p1, …)</c>，并把表名参数加进列表。
        /// <para><paramref name="tableNames"/> 必须非空；「全部表」请根本不要调用本方法。</para>
        /// </summary>
        /// <param name="sql">目标 SQL。</param>
        /// <param name="columnExpression">左值表达式（如 <c>o.name</c>）。</param>
        /// <param name="prefix">方言参数前缀。</param>
        /// <param name="tableNames">物理表名列表（至少一个）。</param>
        /// <param name="parameters">目标参数列表。</param>
        public static void AppendNameFilter(
            StringBuilder sql, string columnExpression, string prefix,
            IList<string> tableNames, IList<ParameterSpec> parameters)
        {
            sql.Append(" AND ").Append(columnExpression).Append(" IN (");
            for (int i = 0; i < tableNames.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(", ");
                }

                string name = prefix + "ddl_n" + i;
                sql.Append(name);
                parameters.Add(ParameterSpec.Input(name, tableNames[i], System.Data.DbType.String));
            }

            sql.Append(')');
        }

        /// <summary>
        /// 追加 <c>AND &lt;column&gt; IN (@ddl_n0, …)</c>，<b>只写占位符、不加参数</b>。
        /// 用于同一份参数在 UNION 两个分支里复用（参数由第一处 <see cref="AppendNameFilter"/> 添加）。
        /// </summary>
        /// <param name="sql">目标 SQL。</param>
        /// <param name="columnExpression">左值表达式。</param>
        /// <param name="prefix">方言参数前缀。</param>
        /// <param name="tableNames">物理表名列表（至少一个）。</param>
        public static void AppendNameFilterPlaceholders(
            StringBuilder sql, string columnExpression, string prefix, IList<string> tableNames)
        {
            sql.Append(" AND ").Append(columnExpression).Append(" IN (");
            for (int i = 0; i < tableNames.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(", ");
                }

                sql.Append(prefix).Append("ddl_n").Append(i);
            }

            sql.Append(')');
        }
    }
}
