using System;
using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 多表 FROM 形态的判定器（「要么全 JOIN，要么全逗号，不混用」），在非法组合上<b>显式失败</b>。
    /// <para>
    /// <b>规则</b>（用户拍板）：
    /// ① 表池为空或只有 1 张表 → <see cref="MultiTableShape.Single"/>，不判定；
    /// ② 表池 &gt; 1 张且<b>没调过任何 JOIN</b> → 逗号形态，但必须有跨表关联谓词，否则是笛卡尔积；
    /// ③ 表池 &gt; 1 张且调过 JOIN → JOIN 形态，要求表池里的表<b>全部</b>接入，
    ///    只要有一张「声明了却没接入」就抛（否则它会静默消失在 SQL 里）。
    /// </para>
    /// <para>
    /// <b>纯函数、无副作用</b>：只读 <c>FromNode</c> 与条件树，不改写 <c>Joins</c>、不挂标记。
    /// 因此同一 <c>FromNode</c> 被多条链共享时（如投影节点与 builder 的节点共享引用），
    /// 重复判定是安全的。
    /// </para>
    /// <para>
    /// <b>调用方必须覆盖两条路径</b>：SELECT（<c>RenderSelect</c>）与多表 DML
    /// （UPDATE / DELETE）。判定本身是方言无关的，只有「判定之后怎么渲染」才归各家。
    /// </para>
    /// </summary>
    public static class MultiTableShapeClassifier
    {
        /// <summary>
        /// 判定多表 FROM 的形态，并在非法组合上<b>显式失败</b>。
        /// </summary>
        /// <param name="from">FROM 节点（表池挂在其 <see cref="FromNode.DeclaredTables"/> 上）。</param>
        /// <param name="where">
        /// 本次语句的 WHERE 条件树。逗号形态靠它索要「跨表关联谓词」——
        /// SELECT 传 <c>SelectNode.Where</c>，多表 UPDATE / DELETE 传 <c>UpdateNode.Where</c> / <c>DeleteNode.Where</c>。
        /// JOIN 形态的关联条件在 <c>Joins[].On</c> 上，不走这里。可为 null。
        /// </param>
        /// <param name="dialectName">方言名，仅用于异常消息。</param>
        /// <returns>该语句的多表形态。</returns>
        public static MultiTableShape Classify(FromNode from, SqlNodeBase where, string dialectName)
        {
            if (from == null)
            {
                return MultiTableShape.Single;
            }

            IList<FromTableRef> pool = from.DeclaredTables;
            if (pool == null || pool.Count <= 1)
            {
                return MultiTableShape.Single;
            }

            if (from.Joins.Count == 0)
            {
                // 逗号形态：关联条件必须在 WHERE 里（若将来有别的谓词来源，
                // 需一并纳入 SqlNodeInspector 的检查范围）。
                if (!SqlNodeInspector.HasCrossTablePredicate(where))
                {
                    throw new NotSupportedException(
                        "From<T1,…,Tn>(别名…) 声明了 " + pool.Count + " 张表但未调用任何 JOIN，"
                        + "本应按逗号连接生成「FROM 表1 别名1, 表2 别名2 …」。"
                        + "但 WHERE 里找不到任何跨表关联条件（形如 别名1.列 = 别名2.列），"
                        + "这样生成的是笛卡尔积，不是关联查询。"
                        + "两条出路：① 在 Where 里补上跨表关联条件；"
                        + "② 若确实要笛卡尔积，请显式调用 CrossJoin（语义自明，不会误读为漏写关联）。",
                        "From 逗号连接缺关联",
                        dialectName,
                        null);
                }

                return MultiTableShape.CommaForm;
            }

            // JOIN 形态：表池里的表必须全部接入（不混用）。
            for (int i = 0; i < pool.Count; i++)
            {
                if (!IsPoolMemberJoined(from, pool[i].Alias))
                {
                    throw new NotSupportedException(
                        "别名 " + pool[i].Alias + "（表 " + DescribePoolTable(pool[i]) + "）"
                        + "已由 From(…) 声明，但本查询调用了 JOIN —— 要么全部用 JOIN 接入，"
                        + "要么全部用逗号连接（不调任何 JOIN），不得混用。"
                        + "当前写法会让 " + pool[i].Alias + " 被静默丢弃：SQL 里根本不会出现这张表。"
                        + "两条出路：① 为 " + pool[i].Alias + " 也补一个 InnerJoin/LeftJoin/CrossJoin；"
                        + "② 若不想用 JOIN，把本查询的 JOIN 全部去掉，改在 Where 里写跨表关联条件（逗号形态）。",
                        "From 多表形态混用",
                        dialectName,
                        null);
                }
            }

            return MultiTableShape.JoinForm;
        }

        /// <summary>该别名是否已接入 FROM（FROM 主表，或某个 JOIN 的右表）。</summary>
        /// <param name="from">FROM 节点。</param>
        /// <param name="alias">待查别名。</param>
        /// <returns>已接入返回 true。</returns>
        public static bool IsPoolMemberJoined(FromNode from, string alias)
        {
            if (from.Alias == alias)
            {
                return true;
            }

            for (int i = 0; i < from.Joins.Count; i++)
            {
                if (from.Joins[i].Target.Alias == alias)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 表池成员是否需要作为「逗号表」渲染出来。
        /// <para>
        /// 两条排除规则：① 它就是主表（已被主表位渲染过）；② 它已被 JOIN / APPLY 消费
        /// （<see cref="FromTableRef.IsConsumed"/>，此时它出现在 JOIN 右表位，不能重复渲染）。
        /// </para>
        /// <para>
        /// 五家渲染器的逗号形态（SELECT 与 DML）都走这一条判据，
        /// 避免「漏跳过导致表名重复」在马太效应下各自演化。
        /// </para>
        /// </summary>
        /// <param name="table">表池成员。</param>
        /// <param name="primaryAlias">主表别名（SELECT 是 <c>from.Alias</c>，DML 是目标表别名）。</param>
        /// <returns>需要渲染返回 true。</returns>
        public static bool ShouldRenderAsCommaTable(FromTableRef table, string primaryAlias)
        {
            if (table.Alias == primaryAlias)
            {
                return false;
            }

            return !table.IsConsumed;
        }

        /// <summary>表池成员在错误消息里的展示名（<c>dbo.t_order</c> / <c>t_order</c>）。</summary>
        /// <param name="table">表池成员。</param>
        /// <returns>展示名。</returns>
        public static string DescribePoolTable(FromTableRef table)
        {
            return string.IsNullOrEmpty(table.Schema)
                ? table.TableName
                : table.Schema + "." + table.TableName;
        }
    }
}
