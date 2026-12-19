using System;

namespace WaahDBL
{
    /// <summary>
    /// 标识符的构建期校验（用户传入的<b>表名 / 别名</b>）。
    /// <para>
    /// <b>为什么需要</b>：渲染时这些名字会整体过 <see cref="Dialect.IDialect.QuoteIdentifier"/>，
    /// 变成<b>一个</b>标识符。一旦用户传进来的不是单个标识符（最典型是带点号的
    /// <c>"dbo.orders"</c>），结果就是 <c>[dbo.orders]</c> —— 一个名字里含点号的表，
    /// 数据库要到<b>运行期</b>才报「对象不存在」。这与「构建期否决、不静默降级」的铁律相悖：
    /// 明明在构建期就能判定这是笔误。
    /// </para>
    /// <para>
    /// <b>为什么是「白名单」而不是「拒绝黑名单」</b>：黑名单永远漏（`;`、`--`、换行、注释符…），
    /// 而表名的合法字符集是明确的。允许的字符：Unicode 字母、数字、<c>_</c>、<c>$</c>、<c>#</c>、<c>@</c> ——
    /// 覆盖中文表名（<c>订单</c>）、SQL Server 临时表（<c>#tmp</c>）、Oracle/PG 的 <c>$</c> 命名。
    /// 其余一律拒绝（点号、各种引号、空白、分号、逗号、括号）。
    /// </para>
    /// </summary>
    internal static class IdentifierGuard
    {
        /// <summary>
        /// 校验「物理表名」是单个合法标识符。
        /// </summary>
        /// <param name="name">用户传入的表名。</param>
        /// <param name="paramName">参数名（用于 <see cref="ArgumentException.ParamName"/>）。</param>
        /// <param name="apiName">报错文案里的 API 名（如 <c>db.Table</c>）。</param>
        internal static void EnsurePhysicalTableName(string name, string paramName, string apiName)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentNullException(
                    paramName,
                    apiName + "(物理表名, 别名?) 的物理表名不能为空 —— 分表必须有真实表名。"
                    + "若只是想给默认表加别名，用 db[\"别名\"] 或 db.From<T>(\"别名\")。");
            }

            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (IsAllowed(c))
                {
                    continue;
                }

                // 点号单独给一条最具体的提示：这是最常见的误用（想写 schema.table）。
                if (c == '.')
                {
                    throw new ArgumentException(
                        apiName + " 的表名 \"" + name + "\" 含点号（位置 " + i + "）。"
                        + "表名必须是**单个**标识符：写成 \"schema.table\" 会被整体当成一个表名渲染成"
                        + " \"schema.table\"（引号包住整串），运行期才报「对象不存在」。"
                        + "两条出路：① 只写裸表名，schema 沿用实体的 [Table(Schema = \"…\")]；"
                        + "② 确实要换 schema 时，请给实体加 [Table(\"t\", Schema = \"other\")]。",
                        paramName);
                }

                throw new ArgumentException(
                    apiName + " 的表名 \"" + name + "\" 含非法字符 '" + c + "'（位置 " + i + "）。"
                    + "合法字符只有：字母（含中文）、数字、下划线、$、#、@。"
                    + "引号、空白、分号、逗号、括号等都会破坏生成的 SQL，故构建期拒绝。",
                    paramName);
            }
        }

        /// <summary>
        /// 校验「逻辑名」是单个合法标识符（临时表名 / 索引名）。
        /// <para>
        /// 与物理表名同一套白名单（字母含中文 / 数字 / _ / $ / # / @），
        /// 但报错文案面向临时表，不出现「分表」「schema.table」这类不相关提示。
        /// </para>
        /// </summary>
        /// <param name="name">用户给的名字。</param>
        /// <param name="paramName">参数名。</param>
        /// <param name="apiName">报错文案里的 API 名。</param>
        internal static void EnsureLogicalName(string name, string paramName, string apiName)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentNullException(paramName, apiName + " 的名字不能为空。");
            }

            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (IsAllowed(c))
                {
                    continue;
                }

                throw new ArgumentException(
                    apiName + " 的名字 \"" + name + "\" 含非法字符 '" + c + "'（位置 " + i + "）。"
                    + "合法字符只有：字母（含中文）、数字、下划线、$、#、@。"
                    + "名字会被整体加引号，引号/空白/点号/分号等都会破坏生成的 SQL，故构建期拒绝。",
                    paramName);
            }
        }

        /// <summary>
        /// 校验「别名」是单个合法标识符（别名同样会被整体加引号）。
        /// </summary>
        /// <param name="alias">用户传入的别名（可为 null，null 直接放行）。</param>
        /// <param name="paramName">参数名。</param>
        /// <param name="apiName">报错文案里的 API 名。</param>
        internal static void EnsureAlias(string alias, string paramName, string apiName)
        {
            if (alias == null)
            {
                return;
            }

            for (int i = 0; i < alias.Length; i++)
            {
                char c = alias[i];
                if (IsAllowed(c))
                {
                    continue;
                }

                throw new ArgumentException(
                    apiName + " 的别名 \"" + alias + "\" 含非法字符 '" + c + "'（位置 " + i + "）。"
                    + "别名必须与表名同规：单个标识符（字母/数字/下划线/$/#/@），"
                    + "否则会被整体加引号，生成引用错位的 SQL。",
                    paramName);
            }
        }

        /// <summary>表名/别名允许的字符集（Unicode 字母 + 数字 + 四个特殊符号）。</summary>
        private static bool IsAllowed(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '#' || c == '@';
        }
    }
}
