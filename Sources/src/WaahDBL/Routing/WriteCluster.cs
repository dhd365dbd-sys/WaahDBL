using System;
using System.Collections.Generic;
using System.Threading;

namespace WaahDBL.Routing
{
    /// <summary>
    /// <b>一个读写分离集群</b> —— 1 个写主 + N 个只读副本。
    /// <para>
    /// <b>为什么是"1 个写主"而不是"多主"</b>：关系型数据库的单集群永远只有<b>一个可写主</b>
    /// （SQL Server AG / MySQL 主从 / PostgreSQL 流复制都一样）。
    /// "多主"只出现在"多个独立集群" —— 那对应的是<b>多个 <see cref="WriteCluster"/></b>，
    /// 由 <see cref="RoutingPolicyBase"/> 选其中一个。
    /// </para>
    /// <para>
    /// <b>一个集群对应一份数据</b>。按客户 / 工厂 / 客户+机型 / 系统分库 —— 每一种分法
    /// 就是"注册 N 个集群 + 写一个选集群的策略"。
    /// </para>
    /// </summary>
    public sealed class WriteCluster
    {
        private int _cursor;

        /// <summary>
        /// 创建一个集群。
        /// </summary>
        /// <param name="name">集群名（用于诊断与 AOP 的 <c>TargetName</c>）。不可为空。</param>
        /// <param name="writerConnectionString">写主连接串。不可为空。</param>
        /// <param name="readers">只读副本（可空 = 读写都走写主）。</param>
        public WriteCluster(string name, string writerConnectionString, params NamedConnection[] readers)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("集群名不能为空。", "name");
            }

            if (string.IsNullOrWhiteSpace(writerConnectionString))
            {
                throw new ArgumentException(
                    "集群 \"" + name + "\" 的写主连接串不能为空。", "writerConnectionString");
            }

            Name = name;
            WriterConnectionString = writerConnectionString;

            List<NamedConnection> list = new List<NamedConnection>();
            if (readers != null)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < readers.Length; i++)
                {
                    NamedConnection r = readers[i];
                    if (r == null)
                    {
                        throw new ArgumentException(
                            "集群 \"" + name + "\" 的 readers[" + i + "] 为 null。", "readers");
                    }

                    if (!seen.Add(r.Name))
                    {
                        throw new ArgumentException(
                            "集群 \"" + name + "\" 的 readers 里有重名连接：\"" + r.Name + "\"。"
                            + "名字要唯一，UseSlaver(\"名字\") 才能确定指向哪条。", "readers");
                    }

                    list.Add(r);
                }
            }

            Readers = list.AsReadOnly();
        }

        /// <summary>集群名。</summary>
        public string Name { get; private set; }

        /// <summary>写主连接串。</summary>
        public string WriterConnectionString { get; private set; }

        /// <summary>只读副本（可能为空）。</summary>
        public IReadOnlyList<NamedConnection> Readers { get; private set; }

        /// <summary>按名字取一个只读副本；找不到返回 null。</summary>
        internal NamedConnection FindReader(string name)
        {
            if (name == null)
            {
                return null;
            }

            for (int i = 0; i < Readers.Count; i++)
            {
                if (string.Equals(Readers[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return Readers[i];
                }
            }

            return null;
        }

        /// <summary>
        /// 轮询取下一个只读副本。
        /// <para>
        /// 用 <see cref="Interlocked"/> 自增而不是普通 ++：虽然 <c>WaahDBLContext</c> 是单线程语义，
        /// 但多个 Context 可能共享同一个集群实例（配置复用），那时游标就是真正的共享状态。
        /// 原子自增让"轮询"在跨 Context 时也不会卡在同一个下标。
        /// </para>
        /// </summary>
        internal NamedConnection NextReader()
        {
            if (Readers.Count == 0)
            {
                return null;
            }

            int index = Interlocked.Increment(ref _cursor) - 1;
            int normalized = index % Readers.Count;

            if (normalized < 0)
            {
                normalized += Readers.Count;
            }

            return Readers[normalized];
        }
    }
}
