using System;
using System.Collections.Concurrent;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// 元数据静态缓存（D30）。
    /// <para>
    /// 首次用到某实体时反射构建，之后只读复用；<b>不做热更新</b>——
    /// 表结构变更走重启，与生产纪律一致（V15 §2.6）。
    /// </para>
    /// <para>
    /// 缓存值本身不可变，因此无需加锁，只要保证"同一类型只构建一次"即可，
    /// <see cref="ConcurrentDictionary{TKey,TValue}"/> 的 GetOrAdd 正好够用。
    /// </para>
    /// </summary>
    public static class MetadataCache
    {
        private static readonly ConcurrentDictionary<Type, TableInfo> Cache =
            new ConcurrentDictionary<Type, TableInfo>();

        /// <summary>
        /// 获取（必要时构建）表元数据。
        /// </summary>
        /// <param name="entityType">实体 CLR 类型。</param>
        /// <returns>只读表元数据。</returns>
        public static TableInfo Get(Type entityType)
        {
            if (entityType == null)
            {
                throw new ArgumentNullException("entityType");
            }

            return Cache.GetOrAdd(entityType, EntityMapper.Map);
        }

        /// <summary>
        /// 获取（必要时构建）表元数据。
        /// </summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <returns>只读表元数据。</returns>
        public static TableInfo Get<T>()
        {
            return Get(typeof(T));
        }

        /// <summary>
        /// 清空缓存。仅测试用——生产路径不应调用（清空后并发构建仍会收敛到同一结果，但会白付一次反射）。
        /// </summary>
        public static void Clear()
        {
            Cache.Clear();
        }
    }
}
