using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 单个 CTE 定义（主计划 §4.7）：<c>WITH [RECURSIVE] name [(cols)] AS (SELECT …)</c>。
    /// <para>
    /// <c>Body</c> 是 CTE 的模板（AS 括号内全部内容）——普通 CTE 是单个 SelectNode，
    /// 递归 CTE 是 <c>seed UNION ALL recursive</c> 的 SetOperationNode。
    /// </para>
    /// </summary>
    public sealed class CteNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Body != null)
            {
                children.Add(Body);
            }


            return children;
        }

        /// <summary>CTE 定义名（<c>WITH name</c> 里的 name）。</summary>
        public string Name { get; private set; }

        /// <summary>CTE 模板（AS (...) 内部：SelectNode 或 SetOperationNode）。</summary>
        public SqlNodeBase Body { get; private set; }

        /// <summary>是否递归 CTE（决定整个 WITH 列表是否加 RECURSIVE 关键字）。</summary>
        public bool IsRecursive { get; private set; }

        /// <summary>显式列名列表（可选，可为空 = 不生成列名）。</summary>
        public IList<string> Columns { get; private set; }

        /// <summary>
        /// 递归深度上限（D235，<c>ctes["x"].WithMaxRecursion(n)</c> 的落点）；<c>null</c> = 未设置。
        /// <para>
        /// <b>它不属于 CTE 定义本身，而是语句级选项</b>：SQL Server 的 <c>OPTION (MAXRECURSION n)</c>
        /// 只能出现在<b>最外层语句</b>末尾，且一条语句只有一个。故这里只是「用户意图」的载体 ——
        /// 真正的落点由渲染器在语句收尾时决定（多份定义取<b>最大值</b>，见
        /// <c>SqlServerRenderer.AppendMaxRecursionOption</c>）。
        /// </para>
        /// <para>
        /// 只有 <c>RecursionDepthLimitForm.StatementHint</c> 的方言会写它；
        /// 其余方言在构建期就处理掉了（无上限 = 无操作，仅会话级 = 构建期否决）。
        /// </para>
        /// </summary>
        public int? MaxRecursion { get; internal set; }

        /// <summary>
        /// 构造 CTE 定义。
        /// </summary>
        /// <param name="name">CTE 名。</param>
        /// <param name="body">模板（SelectNode 或 SetOperationNode）。</param>
        /// <param name="isRecursive">是否递归。</param>
        public CteNode(string name, SqlNodeBase body, bool isRecursive)
        {
            Name = name;
            Body = body;
            IsRecursive = isRecursive;
            Columns = new List<string>();
        }
    }
}
