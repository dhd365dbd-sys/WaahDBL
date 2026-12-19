using System;
using System.Collections.Generic;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// CTE 定义区的<b>非泛型骨架</b>（V32）：承载与行类型无关的部分
    /// —— 已构造的定义清单（<see cref="_definitions"/>）、表位、幂等合并、依赖扁平化、前向引用守卫。
    /// <para>
    /// <b>为什么要有这一层</b>：定义区的泛型子类是按<b>元数</b>生成的
    /// （<c>CteSet&lt;T1&gt;</c> … <c>CteSet&lt;T1..T14&gt;</c>，见 <c>gen_api.py</c>），
    /// 而每个 CTE 各有自己的行类型。但它们消费时表位会进同一条语句，定义必须能
    /// <b>合并成一份 WITH</b>（<see cref="MergeInto"/> 收的是非泛型集合）。
    /// 把这份共享状态放在基类上，不同元数、不同行类型的集合就能合流到同一条语句。
    /// </para>
    /// <para>
    /// 用户侧接触的是生成的泛型子类（<c>db.Ctes&lt;T1, T2&gt;(名…)</c> 产出 <c>CteSet&lt;T1, T2&gt;</c>）；
    /// 本类只作为它们的共同骨架出现。
    /// </para>
    /// </summary>
    public abstract class CteSet
    {
        /// <summary>
        /// 已构造的定义清单（渲染用，按依赖顺序）。
        /// <para>
        /// 与 <see cref="CteSet{T}"/> 的「声明表」的区别：这里是<b>已经构造好</b>的
        /// <see cref="CteNode"/>，那是「<b>可装载</b>的定义体」。
        /// 两者靠消费前的同步收敛 —— 见 <see cref="Definitions"/>。
        /// </para>
        /// </summary>
        internal readonly List<CteNode> _definitions;

        /// <summary>
        /// 从定义列表构造（<b>拷贝</b>，不共享引用 —— 免得 Build 之后 builder 的继续改动渗透进来）。
        /// </summary>
        internal CteSet(IList<CteNode> definitions)
        {
            _definitions = definitions == null
                ? new List<CteNode>()
                : new List<CteNode>(definitions);
        }

        /// <summary>
        /// 已构造的定义个数。
        /// <para>
        /// <b>取值前先同步</b>（与 <see cref="Definitions"/> 同）：声明表里的体是「可装载」的
        /// 活对象，用户随时可能再装一个 —— 不先同步，这个数会停在「上次同步那一刻」，
        /// 与紧接着渲染出来的 WITH 条数对不上。
        /// </para>
        /// <para>
        /// 只算<b>已装载</b>的槽（见 <c>CollectDeclaredNodes</c>）——「已声明、还没装载」
        /// 的槽还不是定义。
        /// </para>
        /// </summary>
        public int Count
        {
            get
            {
                SyncDeclared();
                return _definitions.Count;
            }
        }

        /// <summary>
        /// CTE 表位（<b>带定义区</b>）：<c>ctes["CTE_MAP", "m"]</c>。
        /// <para>
        /// 与单参索引器 <c>ctes["名"]</c>（查询体，定义侧）靠<b>实参个数</b>区分：
        /// 两个下标 = 表位（消费侧 / 自引用），一个下标 = 查询体（装载 / 追加体）。
        /// </para>
        /// <para>
        /// 表位把本定义区一起带上 —— 组装 From 时这些定义会被幂等并入语句的 WITH 列表
        /// （V29 R2 / §5.2：定义区不必写在链上）。
        /// </para>
        /// <para>
        /// 必须两个参数都给（Q4/R3）：漏别名是编译期错误，不会退化成「物理表位」。
        /// </para>
        /// </summary>
        /// <param name="cteName">CTE 名（须在本定义区里声明过，组装语句时校验）。</param>
        /// <param name="alias">表别名（非空）。</param>
        public TableSlot this[string cteName, string alias]
        {
            get { return TableSlot.Cte(cteName, alias, this); }
        }

        /// <summary>
        /// 有序定义列表（先被依赖者在前）。
        /// <para>
        /// <b>V32</b>：取值时先把<b>已声明的定义体</b>同步进来（<see cref="SyncDeclared"/>）——
        /// 声明表里的体是「可装载」的活对象（用户随时可能 <c>ctes["名"] = …</c> 装上锚点），
        /// 而本列表是渲染那一刻的<b>快照</b>。把同步点放在这里，是为了让「声明 → 装载 → 消费」
        /// 三段在用户侧任意顺序书写都能收敛到同一份定义清单。
        /// </para>
        /// <para>
        /// 未装载的定义在此抛（<c>ToCteNode()</c> 内部给出「请装上锚点」的措辞）——
        /// <b>不静默跳过</b>：那会渲染出一个引用了却不存在于 WITH 里的名字。
        /// </para>
        /// </summary>
        internal IList<CteNode> Definitions
        {
            get
            {
                SyncDeclared();
                return _definitions;
            }
        }
        /// <summary>
        /// 把声明表里<b>当前的</b>定义刷进 <see cref="_definitions"/>（子类实现）。
        /// <para>
        /// <b>V32 修的两个真 bug</b>：
        /// </para>
        /// <para>
        /// <b>① 同步从不触发</b>：原实现把同步写在 <c>Definitions</c> 属性的 get 里，
        /// 但真正把定义搬进语句的是 <see cref="MergeInto"/> —— 它直接读 <c>_definitions</c>
        /// 字段，<b>从不经 <c>Definitions</c></b> ⇒ 声明表里已装载的定义根本不进 WITH。
        /// 现在 <see cref="MergeInto"/> 显式调用本方法。
        /// </para>
        /// <para>
        /// <b>② 同步不能只做一次</b>（本批探针实测发现）：递归 CTE 的<b>体</b>里会用
        /// <c>ctes[本名, 别名]</c> 引用自己 —— 那一刻 <c>QueryBuilder</c> 构造会
        /// <c>MergeInto(同一集合, 体的内层 WITH)</c>，于是同步被<b>提前触发</b>，
        /// 拿到的只是「锚点已装、追加体还没入链」的<b>半成品</b>。若把结果一次性缓存，
        /// 之后 <c>UnionAll(…)</c> 加的体<b>永远进不了 WITH</b> ⇒ 渲染出的 CTE 少了
        /// <c>UNION ALL</c> 成员（静默错 SQL）。
        /// </para>
        /// <para>
        /// <b>为什么是「刷新」而不是 <see cref="Union"/> 的「合并」</b>：声明表是同一个集合的
        /// <b>自身状态</b>，同名就是同一个 CTE 的更新（体从「只有锚点」变成「锚点 + 成员」），
        /// 必须<b>按名覆盖</b>。而 <see cref="Union"/> 面对的是<b>别的来源</b>给来的同名定义，
        /// 那才是「同一句话里两种定义」的真冲突，必须抛。两者语义不同，故分开两个方法。
        /// </para>
        /// </summary>
        internal void SyncDeclared()
        {
            List<CteNode> nodes = CollectDeclaredNodes();
            if (nodes == null || nodes.Count == 0)
            {
                return;
            }

            // 依赖先行并入 + 前向引用守卫与 db.Ctes<…>(…) 入口共用同一套规则，
            // 保证产出完全一致的 WITH 顺序。
            RequireNoForwardReference(nodes, null);
            List<CteNode> flat = new List<CteNode>(FlattenDependencies(nodes));

            // 按名刷新：声明表里有的名字，一律用刚算出来的实例覆盖（同名不同实例是正常的
            // —— CteBody.ToCteNode 会在体变化后重算并换新实例）。
            for (int i = 0; i < flat.Count; i++)
            {
                int at = IndexOfName(_definitions, flat[i].Name);
                if (at < 0)
                {
                    _definitions.Add(flat[i]);
                }
                else
                {
                    _definitions[at] = flat[i];
                }
            }
        }

        /// <summary>
        /// 把声明表转成一串 <see cref="CteNode"/>（子类给出自己的声明表）。
        /// <para>基类没有声明表（行类型未知），故本方法在基类上是抽象的。</para>
        /// </summary>
        internal abstract List<CteNode> CollectDeclaredNodes();

        /// <summary>
        /// 空集合（供构建层做累积容器用）。
        /// <para>
        /// 用一个内部具体子类承载 —— <see cref="CteSet"/> 是抽象的（它自己没有行类型、
        /// 没有声明表），而构建层只需要「一个能 <see cref="Union"/> 的 WITH 累积器」。
        /// </para>
        /// </summary>
        internal static CteSet Empty()
        {
            return new CteAccumulator();
        }

        /// <summary>WITH 累积容器（构建层内部用，不声明任何 CTE，只并入别人的定义）。</summary>
        private sealed class CteAccumulator : CteSet
        {
            internal CteAccumulator()
                : base(null)
            {
            }

            internal override List<CteNode> CollectDeclaredNodes()
            {
                return new List<CteNode>();
            }
        }

        /// <summary>
        /// 按名查找定义；不存在返回 <c>null</c>（不抛 —— 调用方需据此做校验）。
        /// <para>标识符比较用 <see cref="StringComparison.Ordinal"/>，与各库对 CTE 名的敏感性一致。</para>
        /// </summary>
        internal CteNode Find(string name)
        {
            for (int i = 0; i < _definitions.Count; i++)
            {
                if (string.Equals(_definitions[i].Name, name, StringComparison.Ordinal))
                {
                    return _definitions[i];
                }
            }

            return null;
        }

        /// <summary>
        /// 幂等合并：按 <c>Name</c> 去重，保留首次出现的顺序；返回是否真的新增了定义。
        /// <para>
        /// 同名且<b>定义体是同一实例</b>（<see cref="object.ReferenceEquals"/>）→ 静默跳过；
        /// 同名但定义体不同 → <b>抛</b>。不静默覆盖：那意味着同一句话里对同一个名字给了两种定义，
        /// 无论取哪一个都是错的（与项目「构建期否决、不静默降级」的铁律一致）。
        /// </para>
        /// </summary>
        internal bool Union(IList<CteNode> other)
        {
            if (other == null || other.Count == 0)
            {
                return false;
            }

            bool added = false;
            for (int i = 0; i < other.Count; i++)
            {
                CteNode incoming = other[i];
                CteNode existing = Find(incoming.Name);

                if (existing == null)
                {
                    _definitions.Add(incoming);
                    added = true;
                    continue;
                }

                if (!object.ReferenceEquals(existing.Body, incoming.Body))
                {
                    throw new InvalidOperationException(
                        "CTE 名 \"" + incoming.Name + "\" 在一条语句里被赋予了两种不同的定义体。"
                        + "同名 CTE 只能有一个定义 —— 请改名，或复用同一个定义实例。");
                }
            }

            return added;
        }

        // ═══════════════════════ V32：声明 / 装载 / 消费 ═══════════════════════

        /// <summary>
        /// 把本定义区里的定义<b>按名幂等并入</b>目标 WITH 列表。
        /// <para>
        /// 这是「定义区随表位带入」的落点（V29 §5.2）：组装 From 时调用一次。
        /// </para>
        /// <para>
        /// <b>同名时的两种情形必须分开</b>（V32 修）：
        /// </para>
        /// <list type="bullet">
        /// <item><b>同实例</b>（<see cref="object.ReferenceEquals"/>）→ 静默跳过。
        ///   这是最常见的情形：同一个集合的多个表位，或递归体的自引用 —— 定义本来就是同一份。</item>
        /// <item><b>异体</b> → <b>抛</b>。修前只比名字、不比体，后到的定义被<b>静默丢弃</b>：
        ///   两个集合各自声明同名 CTE 而体不同时，SQL 里只有先到的那份，另一份不见了 ——
        ///   正是本项目铁律禁止的「静默降级」。同一句话里对同一个名字给了两种定义，
        ///   无论取哪一个都是错的，必须在构建期否决。</item>
        /// </list>
        /// <para>
        /// <b>为什么不能只靠构造期的 <see cref="Union"/></b>：<c>Union</c> 只在<b>同一个集合</b>
        /// 内部去重。两个不同集合的同名冲突第一次相遇就是在<b>这里</b>（它们各自随表位进同一条语句），
        /// 所以守卫必须落在这个汇合点。
        /// </para>
        /// <para>
        /// <b>为什么是 Core 的活、不是 Provider 的</b>：Provider 只渲染 AST，不会反向扫树
        /// 「发现」CTE；定义区必须由 Core 在组装时挂进 <c>SelectNode.With</c>。
        /// </para>
        /// </summary>
        /// <param name="set">要并入的定义区（可为 null）。</param>
        /// <param name="target">目标 WITH 列表（<c>SelectNode.With</c>）。</param>
        internal static void MergeInto(CteSet set, IList<CteNode> target)
        {
            if (set == null || target == null)
            {
                return;
            }

            // ★ 先让声明表落进 _definitions —— 否则「已声明 + 已装载」的定义根本不会被搬进 WITH。
            //   历史缺陷：原实现直接读下面的 _definitions 字段，绕过了 Definitions 属性里的同步。
            set.SyncDeclared();

            if (set._definitions.Count == 0)
            {
                return;
            }

            MergeNodes(set._definitions, target);
        }

        /// <summary>
        /// 把一批<b>已构造</b>的 CTE 定义按名幂等并入 <paramref name="target"/>。
        /// <para>
        /// 与 <see cref="MergeInto"/> 的区别：那个收 <see cref="CteSet"/>（用户声明表），
        /// 本方法收<b>已构造的定义列表</b> —— 用于「子查询里的 CTE 表位」这类
        /// <b>翻译过程中才冒出来</b>的定义：它们不属于任何用户声明的集合，
        /// 只能在翻译时收集、由外层语句统一上提（见 <c>SqlExpressionTranslator.HoistedWith</c>）。
        /// </para>
        /// <para>
        /// <b>去重规则与 <see cref="MergeInto"/> 完全一致</b>（同方法复用，不复制逻辑）：
        /// 同名同实例 → 跳过；同名异体 → 抛。
        /// </para>
        /// </summary>
        /// <param name="incoming">待并入的定义（可为 null / 空）。</param>
        /// <param name="target">目标定义列表（通常就是某个语句节点的 <c>With</c>）。</param>
        internal static void MergeNodes(IList<CteNode> incoming, IList<CteNode> target)
        {
            if (incoming == null || target == null || incoming.Count == 0)
            {
                return;
            }

            for (int i = 0; i < incoming.Count; i++)
            {
                CteNode node = incoming[i];
                bool exists = false;

                for (int j = 0; j < target.Count; j++)
                {
                    CteNode present = target[j];

                    if (!string.Equals(present.Name, node.Name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    // 同名：同实例 → 本来就是同一份定义，静默跳过（幂等）。
                    if (object.ReferenceEquals(present.Body, node.Body))
                    {
                        exists = true;
                        break;
                    }

                    // 同名异体 → 构建期否决（修前是静默丢弃后到的那份）。
                    throw new InvalidOperationException(
                        "CTE 名 \"" + node.Name + "\" 在一条语句里被赋予了两种不同的定义体。"
                        + "同名 CTE 只能有一个定义：请改名，或复用同一个定义实例"
                        + "（把两处引用改成同一个 ctes[名, 别名]）。");
                }

                if (!exists)
                {
                    target.Add(node);
                }
            }
        }

        /// <summary>
        /// <b>依赖先行并入 + 清空本体</b>（V29 §3.3 的缺口②，本批补上）。
        /// <para>
        /// 问题：定义体内若用<b>带定义区的表位</b>（<c>ctes["a","x"]</c>）引用兄弟 CTE，
        /// 那个表位会把 <c>a</c> 的定义并进<b>定义体自己的</b> WITH 列表
        /// （<c>QueryBuilder</c> 构造里的 <c>MergeInto(slot.Set, _node.With)</c>）。
        /// 于是 <c>b</c> 的定义体里嵌了一层 <c>WITH a AS (…)</c> ⇒ 渲染出
        /// <c>WITH b AS (WITH a AS (…) SELECT …) SELECT …</c>：
        /// 同一份定义出现两次，而且<b>子查询里不得有 WITH</b>（SQL Server 直接不接受）。
        /// </para>
        /// <para>
        /// 修法：在组装定义区时把每个定义体<b>自带</b>的 WITH 定义「先行并入」到本定义区
        /// （排在拥有它的定义之前），然后<b>清空本体</b> —— 引用名不动，定义改由语句级
        /// WITH 提供。<c>RequireAllReferencesDefined</c> 因此照样能找到它们。
        /// </para>
        /// <para>
        /// <b>递归</b>：被带出来的定义自己体内也可能有 WITH，故对每个搬出来的定义再走一遍。
        /// 定义体只可能是 <see cref="SelectNode"/> 或 <see cref="SetOperationNode"/>
        /// （见 <c>CteNode.Body</c> 契约）——集合算子的<b>两侧</b>都要扫。
        /// </para>
        /// </summary>
        /// <param name="declared">用户声明顺序的定义列表（本方法不修改这个列表本身）。</param>
        /// <returns>扁平化后的定义列表（被依赖者在前）。</returns>
        internal static IList<CteNode> FlattenDependencies(IList<CteNode> declared)
        {
            List<CteNode> flat = new List<CteNode>();
            if (declared == null)
            {
                return flat;
            }

            for (int i = 0; i < declared.Count; i++)
            {
                HoistBodyDefinitions(declared[i], flat);
                flat.Add(declared[i]);
            }

            return flat;
        }

        /// <summary>
        /// <b>前向引用守卫</b>（P3 收尾发现、本批补上）：CTE 只能引用<b>写在它前面</b>的定义。
        /// <para>
        /// <c>db.Ctes&lt;…&gt;(a, b)</c> 的<b>书写顺序就是渲染顺序</b>。若 <c>b</c> 的定义体引用了
        /// <c>a</c> 却把 <c>b</c> 写在前面，渲染出的是 <c>WITH b AS (…FROM a…), a AS (…)</c>
        /// —— 前向引用，数据库报「对象不存在」，而那本质上是构建期的错。
        /// </para>
        /// <para>
        /// <b>为什么不自动拓扑排序</b>：顺序是用户写下的意图（与「名字必须写在源码里」同一哲学），
        /// 悄悄重排＝静默修复，用户以为自己在控制顺序。按铁律在此<b>否决</b>，并由用户自己调整顺序。
        /// </para>
        /// <para>
        /// <b>自引用不算前向引用</b>：递归 CTE 的体引用自己的名字是合法的，跳过。
        /// 引用名<b>不在本定义区</b>里时也放行 —— 那可能是拼错，
        /// 交给 <see cref="RequireAllReferencesDefined"/> 在渲染前给出更准确的诊断。
        /// </para>
        /// <para>
        /// ⚠️ 必须在 <see cref="FlattenDependencies"/> <b>之前</b>对<b>用户声明顺序</b>校验：
        /// 扁平化会把被依赖者前移，若在其之后校验，前向引用会被悄悄「修好」而永远不报。
        /// </para>
        /// </summary>
        /// <param name="declared">用户声明顺序的定义列表。</param>
        /// <param name="dialectName">方言名（仅用于错误消息）。</param>
        internal static void RequireNoForwardReference(IList<CteNode> declared, string dialectName)
        {
            if (declared == null)
            {
                return;
            }

            for (int i = 0; i < declared.Count; i++)
            {
                List<string> references = new List<string>();
                SqlNodeInspector.CollectCteReferences(declared[i].Body, references);

                for (int k = 0; k < references.Count; k++)
                {
                    string referenced = references[k];

                    // 自引用 = 递归，合法。
                    if (string.Equals(referenced, declared[i].Name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    int j = IndexOfName(declared, referenced);

                    // 不在本定义区 → 留给 RequireAllReferencesDefined 报「引用了却没有定义」。
                    if (j < 0)
                    {
                        continue;
                    }

                    if (j > i)
                    {
                        throw new NotSupportedException(
                            "CTE \"" + declared[i].Name + "\" 的定义体引用了 \"" + referenced + "\"，"
                            + "但 \"" + referenced + "\" 在 db.Ctes<…>(名…) 里写在它后面 ——"
                            + "SQL 的 CTE 只能引用它前面定义好的（前向引用非法）。"
                            + "请把 \"" + referenced + "\" 挪到 \"" + declared[i].Name + "\" 前面。",
                            "CTE",
                            dialectName,
                            null);
                    }
                }
            }
        }

        private static void HoistBodyDefinitions(CteNode definition, List<CteNode> target)
        {
            List<IList<CteNode>> withLists = new List<IList<CteNode>>();
            CollectWithLists(definition.Body, withLists);

            for (int i = 0; i < withLists.Count; i++)
            {
                IList<CteNode> list = withLists[i];

                for (int j = 0; j < list.Count; j++)
                {
                    // 先递归（它自己体内也可能嵌着 WITH），再并入。
                    HoistBodyDefinitions(list[j], target);
                    target.Add(list[j]);
                }

                // 清空本体：定义改由语句级 WITH 提供，引用名不动。
                list.Clear();
            }
        }

        /// <summary>收集一个定义体里全部非空 WITH 列表（集合算子两侧都扫）。</summary>
        private static void CollectWithLists(SqlNodeBase body, List<IList<CteNode>> sink)
        {
            IList<CteNode> direct = WithListOf(body);
            if (direct != null)
            {
                if (direct.Count > 0)
                {
                    sink.Add(direct);
                }

                return;
            }

            SetOperationNode set = body as SetOperationNode;
            if (set != null)
            {
                CollectWithLists(set.Left, sink);
                CollectWithLists(set.Right, sink);
            }
        }

        private static int IndexOfName(IList<CteNode> list, string name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Name, name, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// 渲染前守卫：语句里<b>引用到的每个 CTE 名都必须有定义</b>（V29 三态守卫之二）。
        /// <para>
        /// 引用=表位指向的 CTE 名（主表 / JOIN / 表池 / 嵌套子查询都会扫）；
        /// 定义=语句根节点 WITH 列表里的 <see cref="CteNode"/>。
        /// 引用了却没定义 ⇒ 会渲染出悬空引用（数据库报「对象不存在」），
        /// 而那本质上是构建期的错 —— 按铁律在此否决，不留给数据库。
        /// </para>
        /// <para>
        /// <b>递归 CTE 不受影响</b>：体里引用自己的名字，而自己的定义就在 WITH 里，两边同名 → 通过。
        /// </para>
        /// <para>
        /// 为什么只查<b>根节点</b>的 WITH：本库新 API 只把定义挂在语句根
        /// （<c>QueryBuilder</c> / <c>MultiTableQueryBuilder</c> 构造时并入 <c>_node.With</c>），
        /// 不会往子查询里塞定义。
        /// </para>
        /// </summary>
        /// <param name="node">语句根节点。</param>
        /// <param name="dialectName">方言名（仅用于错误消息）。</param>
        internal static void RequireAllReferencesDefined(SqlNodeBase node, string dialectName)
        {
            if (node == null)
            {
                return;
            }

            List<string> references = new List<string>();
            SqlNodeInspector.CollectCteReferences(node, references);

            if (references.Count == 0)
            {
                return;
            }

            IList<CteNode> with = WithListOf(node);
            for (int i = 0; i < references.Count; i++)
            {
                bool found = false;
                if (with != null)
                {
                    for (int j = 0; j < with.Count; j++)
                    {
                        if (string.Equals(with[j].Name, references[i], StringComparison.Ordinal))
                        {
                            found = true;
                            break;
                        }
                    }
                }

                if (!found)
                {
                    throw new NotSupportedException(
                        "语句引用了 CTE \"" + references[i] + "\"，但整条语句里没有它的定义。"
                        + "请用 ctes[\"" + references[i] + "\", \"别名\"] 把定义区一起带上"
                        + "（或先 db.Ctes<…>(名…) 建好、再交给表位），或者修正拼错的名字。",
                        "CTE",
                        dialectName,
                        null);
                }
            }
        }

        /// <summary>
        /// 取一个语句节点的 WITH 列表。
        /// <para>
        /// ★ <b>按接口取，不按具体类型逐个 if</b>：原来这里写了 4 个 <c>as</c> 分支
        /// （Select / Insert / Update / Delete）。新增一个实现 <see cref="IWithStatement"/>
        /// 的节点（例如 <c>SetOperationNode</c>）时，接口契约已经满足、渲染器也已经支持，
        /// 唯独这个白名单没跟上 ⇒ 明明有定义却报「引用了但没有定义」，且看不出原因。
        /// 按接口取则新节点自动纳入覆盖。
        /// </para>
        /// </summary>
        private static IList<CteNode> WithListOf(SqlNodeBase node)
        {
            IWithStatement statement = node as IWithStatement;
            return statement == null ? null : statement.With;
        }
    }
}
