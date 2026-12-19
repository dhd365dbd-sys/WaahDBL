using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// INSERT 语句节点（主计划 §5.1）。支持单行 / 多行 VALUES，以及 INSERT INTO SELECT。
    /// <para>
    /// 当 <see cref="SelectSource"/> 非 null 时渲染 <c>INSERT INTO … SELECT …</c>（主计划 §5.1.3）；
    /// 否则渲染 <c>INSERT INTO … VALUES …</c>。
    /// </para>
    /// </summary>
    public sealed class InsertNode : SqlNodeBase, IWithStatement
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Target != null)
            {
                children.Add(Target);
            }

            if (Columns != null)
            {
                for (int i = 0; i < Columns.Count; i++)
                {
                    children.Add(Columns[i]);
                }
            }

            if (Rows != null)
            {
                for (int i = 0; i < Rows.Count; i++)
                {
                    IList<SqlNodeBase> row = Rows[i];
                    for (int j = 0; j < row.Count; j++)
                    {
                        children.Add(row[j]);
                    }
                }
            }

            if (SelectSource != null)
            {
                children.Add(SelectSource);
            }

            if (With != null)
            {
                for (int i = 0; i < With.Count; i++)
                {
                    children.Add(With[i]);
                }
            }


            return children;
        }

        /// <summary>目标表。</summary>
        public FromNode Target { get; private set; }

        /// <summary>要插入的列（有序）。</summary>
        public IList<ColumnNode> Columns { get; private set; }

        /// <summary>行集：每行是一组与 Columns 对齐的值表达式（参数化）。</summary>
        public IList<IList<SqlNodeBase>> Rows { get; private set; }

        /// <summary>SELECT 源（INSERT INTO SELECT）。null = 走 VALUES。</summary>
        public SelectNode SelectSource { get; internal set; }

        /// <summary>
        /// 「插入一行全默认值」（<c>.DefaultValues()</c>，D141）：为 true 时 <see cref="Columns"/> 与
        /// <see cref="Rows"/> <b>都为空</b>，渲染器自己写该方言的省略列形态
        /// （<c>DEFAULT VALUES</c> / <c>() VALUES ()</c>）。
        /// <para>
        /// Oracle 不走这个标志：它的两种省略列写法都语法错，构建器会把列清单补齐并给每列一个
        /// <see cref="DefaultValueNode"/>，于是走<b>常规</b>渲染路径（<c>(c1, c2) VALUES (DEFAULT, DEFAULT)</c>）。
        /// 这也是为什么本标志是「bool 而非写法枚举」—— 写法属于方言语法细节，
        /// 「要不要补列」才是构建层需要知道的（已由能力位 <c>InsertDefaultValuesForm</c> 决定）。
        /// </para>
        /// </summary>
        public bool DefaultValues { get; internal set; }

        /// <summary>
        /// 是否「冲突即跳过」（<c>InsertBuilder.IgnoreConflicts()</c>，D392）：
        /// 撞上唯一约束冲突的行不插入、不报错，其余行照常插入；
        /// 非唯一冲突错误（NOT NULL / CHECK / 外键）仍按常规报错。
        /// <para>
        /// 五家落法（由能力位 <c>SupportsKeylessConflictSkip</c> 在构建期裁决）：
        /// PostgreSQL / SQLite 在语句尾部追加 <c>ON CONFLICT DO NOTHING</c>（无冲突目标 =
        /// 任意唯一/排他约束冲突都跳过；SQLite 真库实测 2026-12-19）；
        /// MySQL 追加 <c>ON DUPLICATE KEY UPDATE 首列 = 表.首列</c>（值不变，但语句仍是 UPDATE ——
        /// 同 <c>UpsertBuilder.DoNothing()</c> 的 D136 方言限制）；
        /// SQL Server / Oracle 无法表达无键形态，能力位为 false，
        /// 构建期在 <c>IgnoreConflicts()</c> 就被否决。
        /// </para>
        /// <para>
        /// 与 <see cref="DefaultValues"/> 互斥（构建期否决），且不参与 <c>ExecuteBulk*</c>
        /// （驱动原生批量通道不解析 SQL 子句）。
        /// </para>
        /// </summary>
        public bool IgnoreConflicts { get; internal set; }

        /// <summary>OUTPUT/RETURNING 投影列。null = 无 OUTPUT。</summary>
        public IList<Dialect.OutputColumn> Output { get; internal set; }

        /// <summary>
        /// WITH 子句的 CTE 定义列表（V22）。空 = 无 WITH。
        /// <para>
        /// 本字段是<b>整条 INSERT 语句唯一的 WITH 载体</b>：<see cref="SelectSource"/> 自带的
        /// WITH 必须由构建层提升到这里并清空（见 <c>InsertBuilder</c> 的 hoisting），
        /// 故渲染器只需读本字段，无需反向查找子查询。
        /// </para>
        /// </summary>
        public IList<CteNode> With { get; private set; }

        /// <summary>
        /// 构造 INSERT 节点。
        /// </summary>
        /// <param name="target">目标表（无别名）。</param>
        /// <param name="columns">列集合。</param>
        /// <param name="rows">行集。</param>
        public InsertNode(FromNode target, IList<ColumnNode> columns, IList<IList<SqlNodeBase>> rows)
        {
            Target = target;
            Columns = columns;
            Rows = rows;
            With = new List<CteNode>();
        }
    }

    /// <summary>
    /// UPDATE 语句节点（主计划 §5.2）。单表 + Set 表达式，或 §5.2.2 多表（<see cref="From"/> 承载 JOIN 树）。
    /// </summary>
    public sealed class UpdateNode : SqlNodeBase, IWithStatement
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Target != null)
            {
                children.Add(Target);
            }

            if (From != null)
            {
                children.Add(From);
            }

            if (Set != null)
            {
                for (int i = 0; i < Set.Count; i++)
                {
                    children.Add(Set[i]);
                }
            }

            if (Where != null)
            {
                children.Add(Where);
            }

            if (With != null)
            {
                for (int i = 0; i < With.Count; i++)
                {
                    children.Add(With[i]);
                }
            }


            return children;
        }

        /// <summary>目标表（主表）。多表时目标表仍是本字段，关联表在 <see cref="From"/> 的 Joins 里。</summary>
        public FromNode Target { get; private set; }

        /// <summary>
        /// 多表数据源（主计划 §5.2.2）。null = 单表（走 <see cref="Target"/>）；
        /// 非 null = 多表（<see cref="Target"/> 是主表，本 From 的 Joins 是关联表）。
        /// </summary>
        public FromNode From { get; internal set; }

        /// <summary>SET 子句（列 → 值表达式，有序）。</summary>
        public IList<SetAssignment> Set { get; private set; }

        /// <summary>WHERE 条件。null = 无条件（全表更新，危险，需防线）。</summary>
        public SqlNodeBase Where { get; private set; }

        /// <summary>OUTPUT/RETURNING 投影列。null = 无 OUTPUT。</summary>
        public IList<Dialect.OutputColumn> Output { get; internal set; }

        /// <summary>WITH 子句的 CTE 定义列表（V22）。空 = 无 WITH。</summary>
        public IList<CteNode> With { get; private set; }

        /// <summary>
        /// 构造 UPDATE 节点。
        /// </summary>
        /// <param name="target">目标表。</param>
        /// <param name="set">SET 子句。</param>
        /// <param name="where">WHERE 条件，可为 null。</param>
        public UpdateNode(FromNode target, IList<SetAssignment> set, SqlNodeBase where)
        {
            Target = target;
            Set = set;
            Where = where;
            With = new List<CteNode>();
        }
    }

    /// <summary>
    /// UPDATE 的一条 SET 赋值：目标列 + 值表达式。
    /// </summary>
    public sealed class SetAssignment : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Column != null)
            {
                children.Add(Column);
            }

            if (Value != null)
            {
                children.Add(Value);
            }


            return children;
        }

        /// <summary>目标列。</summary>
        public ColumnNode Column { get; private set; }

        /// <summary>值表达式（常量参数 / 自引用表达式）。</summary>
        public SqlNodeBase Value { get; private set; }

        /// <summary>构造一条 SET 赋值。</summary>
        public SetAssignment(ColumnNode column, SqlNodeBase value)
        {
            Column = column;
            Value = value;
        }
    }

    /// <summary>
    /// DELETE 语句节点（主计划 §5.3）。单表，或 §5.3.2 多表（<see cref="From"/> 承载 JOIN 树）。
    /// </summary>
    public sealed class DeleteNode : SqlNodeBase, IWithStatement
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Target != null)
            {
                children.Add(Target);
            }

            if (From != null)
            {
                children.Add(From);
            }

            if (Where != null)
            {
                children.Add(Where);
            }

            if (With != null)
            {
                for (int i = 0; i < With.Count; i++)
                {
                    children.Add(With[i]);
                }
            }


            return children;
        }

        /// <summary>目标表（主表）。多表时目标表仍是本字段，关联表在 <see cref="From"/> 的 Joins 里。</summary>
        public FromNode Target { get; private set; }

        /// <summary>
        /// 多表数据源（主计划 §5.3.2）。null = 单表（走 <see cref="Target"/>）；
        /// 非 null = 多表（<see cref="Target"/> 是主表，本 From 的 Joins 是关联表）。
        /// </summary>
        public FromNode From { get; internal set; }

        /// <summary>WHERE 条件。null = 无条件（全表删除，危险，需防线）。</summary>
        public SqlNodeBase Where { get; private set; }

        /// <summary>OUTPUT/RETURNING 投影列。null = 无 OUTPUT。</summary>
        public IList<Dialect.OutputColumn> Output { get; internal set; }

        /// <summary>WITH 子句的 CTE 定义列表（V22）。空 = 无 WITH。</summary>
        public IList<CteNode> With { get; private set; }

        /// <summary>构造 DELETE 节点。</summary>
        public DeleteNode(FromNode target, SqlNodeBase where)
        {
            Target = target;
            Where = where;
            With = new List<CteNode>();
        }
    }
}
