using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// SELECT 列表的一项：表达式 + 可选列别名。
    /// </summary>
    public sealed class SelectItem : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Expression != null)
            {
                children.Add(Expression);
            }


            return children;
        }

        /// <summary>投影表达式（M1 只支持列引用）。</summary>
        public SqlNodeBase Expression { get; private set; }

        /// <summary>结果集列别名（AS 后那段）。null = 不生成 AS。</summary>
        public string Alias { get; private set; }

        /// <summary>
        /// 构造投影项。
        /// </summary>
        /// <param name="expression">投影表达式。</param>
        /// <param name="alias">列别名，可为 null。</param>
        public SelectItem(SqlNodeBase expression, string alias)
        {
            Expression = expression;
            Alias = alias;
        }

        /// <summary>
        /// 改写列别名 —— <b>只给「派生表列名对齐」用</b>（V89 B0）。
        /// <para>
        /// <b>为什么需要它</b>：<c>WithApply</c> / <c>WithSubQuery</c> 把一个投影查询变成
        /// 派生表后，外层对该表的列引用仍按<b>实体的物理列名</b>生成（<c>"o"."orderno"</c>），
        /// 而派生表暴露的列名是投影的<b>属性名</b>（<c>AS "OrderNo"</c>）。
        /// 当实体带 <c>[Column(Name = "orderno")]</c> 这类重命名时，两者在<b>大小写敏感的库</b>
        /// （PG / Oracle）上不匹配 ⇒ <c>42703 / ORA-00904 列不存在</c>；
        /// SQL Server / MySQL 因标识符大小写不敏感而侥幸通过。
        /// </para>
        /// <para>
        /// 所以构建派生表时要把别名改写成目标实体的物理列名，让「派生表列名」与
        /// 「外层列引用的列名」出自同一处元数据。
        /// </para>
        /// </summary>
        /// <param name="alias">新的列别名。</param>
        internal void RenameAlias(string alias)
        {
            Alias = alias;
        }
    }
}
