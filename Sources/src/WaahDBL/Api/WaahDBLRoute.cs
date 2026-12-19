namespace WaahDBL
{
    /// <summary>
    /// <b>带路由覆盖的查询门面</b>（D288）—— 由 <c>db.UseMaster()</c> / <c>db.UseSlaver()</c> 返回。
    /// <para>
    /// <b>它不是 Context</b>：不持有连接、不持有事务、不留状态。它只做一件事 ——
    /// 把"这次用主库 / 用副本"的意图<b>快照</b>到接下来创建的那条查询上。
    /// 用完即弃，不存在"忘记恢复"的问题。
    /// </para>
    /// <para>
    /// <b>为什么只在 From 之前用</b>（而不是 <c>From(...).Master()</c>）：路由是<b>查询之前的意向</b>，
    /// 不是查询的属性。写成 <c>UseMaster().From&lt;T&gt;()</c> 就不需要给 8 个
    /// <c>IFrom&lt;T1..T14&gt;</c> 各加一个方法。
    /// </para>
    /// <para>
    /// <b>只支持 1 表</b>：多表链（<c>From&lt;T1, T2&gt;</c>）暂不提供覆盖 ——
    /// 多表要强制主库请包事务。
    /// </para>
    /// </summary>
    public sealed class WaahDBLRoute
    {
        private readonly WaahDBLContext _context;
        private readonly RouteOverride _routeOverride;

        internal WaahDBLRoute(WaahDBLContext context, RouteOverride routeOverride)
        {
            _context = context;
            _routeOverride = routeOverride;
        }

        /// <summary>本次查询的覆盖说明（诊断用）。</summary>
        public override string ToString()
        {
            return _routeOverride.ToString();
        }

        /// <summary>
        /// <b>带覆盖的裸 SQL 门面</b>（D288）—— 手写 SQL 也能声明意图。
        /// <code>
        /// db.UseSlaver().Ado.ExecuteReader("SELECT * FROM big_table");   // → 副本
        /// db.UseMaster().Ado.ExecuteNonQuery("UPDATE ...");              // → 写主
        /// </code>
        /// <para>
        /// <b>覆盖随门面实例走</b>（P42）：每次读本属性都返回一个<b>新的</b> <see cref="Ado"/>，
        /// 它把这次的覆盖带在自己的命令上。所以：
        /// <list type="bullet">
        /// <item>只取门面、不发命令 ⇒ 什么都不影响（没有"待消费"状态可泄漏）；</item>
        /// <item><c>var a = db.UseMaster().Ado;</c> 之后再用 <c>a</c> 发的每条命令，
        /// 都按主库 —— 意图属于门面，不属于"下一条语句"。</item>
        /// </list>
        /// </para>
        /// <para>
        /// ⚠️ 与 <c>db.Ado</c> 不是同一个对象（那个不带覆盖），<b>别把它们混着存</b>。
        /// </para>
        /// </summary>
        public Ado Ado
        {
            get { return new Ado(_context, _routeOverride); }
        }

        /// <summary>从物理表 / 表别名开始一条查询（覆盖仅作用于这一条）。</summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <param name="alias">表别名。</param>
        public IFrom<T> From<T>(string alias = null) where T : class
        {
            return _context.CreateRouteBuilder<T>(alias, null, _routeOverride);
        }

        /// <summary>2 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2> From<T1, T2>(string a1, string a2)
            where T1 : class
            where T2 : class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2>(a1, a2);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>3 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3> From<T1, T2, T3>(string a1, string a2, string a3)
            where T1 : class
            where T2 : class
            where T3 : class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3>(a1, a2, a3);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>4 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4> From<T1, T2, T3, T4>(string a1, string a2, string a3, string a4)
            where T1 : class
            where T2 : class
            where T3 : class
            where T4 : class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4>(a1, a2, a3, a4);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>5 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5> From<T1, T2, T3, T4, T5>(string a1, string a2, string a3, string a4, string a5)
            where T1 : class
            where T2 : class
            where T3 : class
            where T4 : class
            where T5 : class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5>(a1, a2, a3, a4, a5);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>6 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6> From<T1, T2, T3, T4, T5, T6>(string a1, string a2, string a3, string a4, string a5, string a6)
            where T1 : class
            where T2 : class
            where T3 : class
            where T4 : class
            where T5 : class
            where T6 : class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5, T6>(a1, a2, a3, a4, a5, a6);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>7 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7> From<T1, T2, T3, T4, T5, T6, T7>(string a1, string a2, string a3, string a4, string a5, string a6, string a7)
            where T1 : class
            where T2 : class
            where T3 : class
            where T4 : class
            where T5 : class
            where T6 : class
            where T7 : class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5, T6, T7>(a1, a2, a3, a4, a5, a6, a7);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>8 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8> From<T1, T2, T3, T4, T5, T6, T7, T8>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8)
            where T1 : class
            where T2 : class
            where T3 : class
            where T4 : class
            where T5 : class
            where T6 : class
            where T7 : class
            where T8 : class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5, T6, T7, T8>(a1, a2, a3, a4, a5, a6, a7, a8);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>9 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9> From<T1, T2, T3, T4, T5, T6, T7, T8, T9>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9)
            where
            T1
            :
            class
            where
            T2
            :
            class
            where
            T3
            :
            class
            where
            T4
            :
            class
            where
            T5
            :
            class
            where
            T6
            :
            class
            where
            T7
            :
            class
            where
            T8
            :
            class
            where
            T9
            :
            class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5, T6, T7, T8, T9>(a1, a2, a3, a4, a5, a6, a7, a8, a9);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>10 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10)
            where
            T1
            :
            class
            where
            T2
            :
            class
            where
            T3
            :
            class
            where
            T4
            :
            class
            where
            T5
            :
            class
            where
            T6
            :
            class
            where
            T7
            :
            class
            where
            T8
            :
            class
            where
            T9
            :
            class
            where
            T10
            :
            class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>11 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10, string a11)
            where
            T1
            :
            class
            where
            T2
            :
            class
            where
            T3
            :
            class
            where
            T4
            :
            class
            where
            T5
            :
            class
            where
            T6
            :
            class
            where
            T7
            :
            class
            where
            T8
            :
            class
            where
            T9
            :
            class
            where
            T10
            :
            class
            where
            T11
            :
            class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>12 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10, string a11, string a12)
            where
            T1
            :
            class
            where
            T2
            :
            class
            where
            T3
            :
            class
            where
            T4
            :
            class
            where
            T5
            :
            class
            where
            T6
            :
            class
            where
            T7
            :
            class
            where
            T8
            :
            class
            where
            T9
            :
            class
            where
            T10
            :
            class
            where
            T11
            :
            class
            where
            T12
            :
            class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>13 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10, string a11, string a12, string a13)
            where
            T1
            :
            class
            where
            T2
            :
            class
            where
            T3
            :
            class
            where
            T4
            :
            class
            where
            T5
            :
            class
            where
            T6
            :
            class
            where
            T7
            :
            class
            where
            T8
            :
            class
            where
            T9
            :
            class
            where
            T10
            :
            class
            where
            T11
            :
            class
            where
            T12
            :
            class
            where
            T13
            :
            class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>14 表查询（覆盖仅作用于这一条）。</summary>
        public IFrom<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14> From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(string a1, string a2, string a3, string a4, string a5, string a6, string a7, string a8, string a9, string a10, string a11, string a12, string a13, string a14)
            where
            T1
            :
            class
            where
            T2
            :
            class
            where
            T3
            :
            class
            where
            T4
            :
            class
            where
            T5
            :
            class
            where
            T6
            :
            class
            where
            T7
            :
            class
            where
            T8
            :
            class
            where
            T9
            :
            class
            where
            T10
            :
            class
            where
            T11
            :
            class
            where
            T12
            :
            class
            where
            T13
            :
            class
            where
            T14
            :
            class
        {
            _context.PendingMultiRouteOverride = _routeOverride;
            try
            {
                return _context.From<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14);
            }
            finally
            {
                // ★ 清空：From 内部若抛（表位校验 / 类型不匹配），pending 不能残留，
                //   否则下一次无关的 Ado 调用会误用这次的路由意图。
                _context.PendingMultiRouteOverride = null;
            }

        }

        /// <summary>从表位开始一条查询（覆盖仅作用于这一条）。</summary>
        /// <typeparam name="T">实体类型。</typeparam>
        /// <param name="slot">表位（物理表 / CTE / 临时表）。</param>
        public IFrom<T> From<T>(TableSlot slot) where T : class
        {
            if (slot == null)
            {
                throw new System.ArgumentNullException("slot");
            }

            return _context.CreateRouteBuilder<T>(null, slot, _routeOverride);
        }
    }
}
