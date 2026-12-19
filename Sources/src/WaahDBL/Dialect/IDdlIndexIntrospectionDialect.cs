using System.Collections.Generic;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 可选<b>索引读取</b>能力接口（D366）：返回手工创建的普通 / 唯一索引、部分索引，
    /// 以及表达式索引（D390）与 MySQL 前缀索引（D390）。
    /// <para>
    /// <b>结果列名固定</b>（核心按列名取值）：
    /// <c>table_schema, table_name, index_name, is_unique, ordinal, column_name, is_descending,
    /// filter_expression, expression, prefix_length</c>。<c>ordinal</c> 从 1 起；
    /// <c>is_unique</c> / <c>is_descending</c> 为 0 / 1；
    /// <c>filter_expression</c> 是部分索引的谓词原文，<b>不是部分索引时为 NULL</b>。
    /// </para>
    /// <para>
    /// <b>表达式键与普通列键的区分</b>：普通列给 <c>column_name</c>、<c>expression = NULL</c>；
    /// 表达式键给 <c>column_name = NULL</c>、<c>expression = 目录原文</c>；
    /// MySQL 前缀键给 <c>column_name</c> 与 <c>prefix_length</c>（其余方言该列恒 NULL）。
    /// <b>SQLite 的表达式键两列都是 NULL</b>（<c>pragma_index_xinfo</c> 只给 <c>cid = -2</c>，
    /// 原文在建表文本里，不解析 DDL）。
    /// </para>
    /// <para>
    /// <b>范围</b>：排除主键索引、唯一约束背书索引（方言目录能区分时）、全文 / 空间索引，
    /// 以及 SQL Server / PostgreSQL 的 INCLUDE 列。
    /// MySQL 无法从目录区分唯一约束与唯一索引，唯一索引可能来自约束。
    /// </para>
    /// <para>
    /// <b>部分索引必须出现（D376）</b>：此前三家都在查询里过滤掉它们
    /// （SQL Server <c>has_filter = 0</c>、PostgreSQL <c>indpred IS NULL</c>、
    /// SQLite <c>partial = 0</c>），后果是 <c>db.Schema.IndexExists</c> 对
    /// <b>真实存在的部分索引返回 false</b> —— 调用方以为没建，再建一次就撞名。
    /// 现在它们会返回，谓词进 <c>filter_expression</c>。
    /// <b>SQLite 的谓词只能从 <c>sqlite_master.sql</c> 文本里读</b>（解析 DDL 文本是本库禁区），
    /// 所以它这一列<b>恒为 NULL</b>：「不是部分索引」与「读不到谓词」在 SQLite 上无法区分。
    /// </para>
    /// <para>
    /// <b>表达式索引与 Oracle DESC（D390）</b>：此前表达式索引在三家被过滤
    /// （PostgreSQL <c>indexprs IS NULL</c>、MySQL <c>COLUMN_NAME IS NOT NULL</c>、
    /// Oracle 只读 <c>NORMAL</c> 排除 <c>FUNCTION-BASED NORMAL</c>）、SQLite 排除 <c>cid = -2</c>，
    /// 后果与部分索引相同（<c>IndexExists</c> 返回 false、<c>CompareEntity</c> 误判）。
    /// Oracle 的 <c>DESC</c> 索引也登记为 <c>FUNCTION-BASED NORMAL</c>（隐藏 <c>SYS_NC…</c> 列，
    /// <c>ALL_IND_EXPRESSIONS</c> 里只是 <c>"列名"</c>），D390 起同样读回为列键 + 降序。
    /// MySQL 函数索引依赖 <c>STATISTICS.EXPRESSION</c>（<b>8.0.13+</b>；低版本上这条查询会直接报列不存在）。
    /// </para>
    /// </summary>
    public interface IDdlIndexIntrospectionDialect
    {
        /// <summary>渲染索引目录查询。</summary>
        /// <param name="schema">物理 schema / owner；null = 当前默认 schema。</param>
        /// <param name="tableNames">物理表名列表；null = 不过滤表名。</param>
        /// <returns>待执行的查询计划。</returns>
        DdlIntrospectionPlan RenderIndexQuery(string schema, IList<string> tableNames);
    }
}
