using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests.Metadata
{
    /// <summary>
    /// 元数据映射与目录测试（V15 §2）。
    /// <para>
    /// 这一层是前面所有设计轮次的公共依赖：Upsert 的冲突键、自增回填、类型白名单、
    /// 只读视图防线，全部读它。它错一格，上层全错。
    /// </para>
    /// </summary>
    public class EntityMapperTests
    {
        [Fact]
        public void 表名与架构_从特性读取()
        {
            TableInfo table = EntityMapper.Map(typeof(MetaProbe));

            Assert.Equal("t_meta", table.TableName);
            Assert.Equal("dbo", table.Schema);
            Assert.Equal("dbo.t_meta", table.FullName);
            Assert.False(table.ReadOnly);
        }

        [Fact]
        public void 无特性时_表名等于类名且不复数化()
        {
            TableInfo table = EntityMapper.Map(typeof(NoAttributeProbe));

            Assert.Equal("NoAttributeProbe", table.TableName);
            Assert.Null(table.Schema);
            Assert.Equal("NoAttributeProbe", table.FullName);
        }

        [Fact]
        public void 只读视图_ReadOnly为真()
        {
            TableInfo table = EntityMapper.Map(typeof(ReadOnlyProbe));

            Assert.True(table.ReadOnly);
        }

        [Fact]
        public void 列名_缺省恒等_指定则覆盖()
        {
            TableInfo table = EntityMapper.Map(typeof(MetaProbe));

            Assert.Equal("col_a", table.FindColumn("A").ColumnName);
            Assert.Equal("B", table.FindColumn("B").ColumnName);
        }

        [Fact]
        public void 忽略列与计算属性_都不进映射()
        {
            TableInfo table = EntityMapper.Map(typeof(MetaProbe));

            Assert.Null(table.FindColumn("Ignored"));
            Assert.Null(table.FindColumn("Computed"));

            // Id / A / B / C / D 共 5 列
            Assert.Equal(5, table.Columns.Count);
        }

        [Fact]
        public void 主键与自增_必须显式声明才认()
        {
            TableInfo table = EntityMapper.Map(typeof(MetaProbe));

            Assert.Single(table.PrimaryKeys);
            Assert.Equal("Id", table.PrimaryKeys[0].PropertyName);
            Assert.Single(table.IdentityColumns);
            Assert.True(table.PrimaryKeys[0].IsIdentity);
        }

        [Fact]
        public void 名为Id的属性_不会被自动当主键()
        {
            // D27 拍板：不自动识别。NoAttributeProbe 的 Id 属性没有 [Column(IsPrimary)],
            // 因此 PrimaryKeys 必须是空的——若哪天有人加了 FreeSql 式猜测，这条会红。
            TableInfo table = EntityMapper.Map(typeof(NoAttributeProbe));

            Assert.Empty(table.PrimaryKeys);
        }

        [Fact]
        public void 唯一约束_单列与组合统一进清单()
        {
            TableInfo table = EntityMapper.Map(typeof(MetaProbe));

            Assert.Equal(2, table.UniqueConstraints.Count);

            // 一条单列唯一（B）
            int singleColumn = 0;
            int composite = 0;
            for (int i = 0; i < table.UniqueConstraints.Count; i++)
            {
                if (table.UniqueConstraints[i].Count == 1)
                {
                    singleColumn++;
                    Assert.Equal("B", table.UniqueConstraints[i][0].PropertyName);
                }
                else if (table.UniqueConstraints[i].Count == 2)
                {
                    composite++;
                    Assert.Equal("g1", table.UniqueConstraints[i][0].UniqueGroup);
                }
            }

            Assert.Equal(1, singleColumn);
            Assert.Equal(1, composite);
        }

        [Fact]
        public void 长度与精度_被保留()
        {
            TableInfo table = EntityMapper.Map(typeof(MetaProbe));

            Assert.Equal(50, table.FindColumn("A").Length);
        }

        [Fact]
        public void 类型不在白名单_构建期抛()
        {
            NotSupportedException exception = Assert.Throws<NotSupportedException>(
                () => EntityMapper.Map(typeof(UnsupportedTypeProbe)));

            Assert.Equal("类型白名单", exception.Feature);
        }

        [Fact]
        public void 显式标Column但无setter_构建期抛()
        {
            NotSupportedException exception = Assert.Throws<NotSupportedException>(
                () => EntityMapper.Map(typeof(ReadOnlyColumnProbe)));

            Assert.Equal("Column 映射", exception.Feature);
        }

        [Fact]
        public void 组合唯一只剩一列_构建期抛()
        {
            NotSupportedException exception = Assert.Throws<NotSupportedException>(
                () => EntityMapper.Map(typeof(SingleUniqueGroupProbe)));

            Assert.Equal("组合唯一", exception.Feature);
        }

        [Fact]
        public void 缓存_同类型返回同一实例()
        {
            MetadataCache.Clear();

            TableInfo first = MetadataCache.Get(typeof(MetaProbe));
            TableInfo second = MetadataCache.Get(typeof(MetaProbe));

            Assert.Same(first, second);
        }
    }

    /// <summary>
    /// 类型白名单测试（V15 §2.4 共 12 项）。
    /// </summary>
    public class TypeRegistryTests
    {
        [Theory]
        [InlineData(typeof(bool))]
        [InlineData(typeof(Guid))]
        [InlineData(typeof(decimal))]
        [InlineData(typeof(DateTime))]
        [InlineData(typeof(byte[]))]
        [InlineData(typeof(string))]
        [InlineData(typeof(int))]
        [InlineData(typeof(long))]
        [InlineData(typeof(short))]
        [InlineData(typeof(double))]
        [InlineData(typeof(float))]
        public void 白名单内类型_可解析(Type clrType)
        {
            Assert.True(TypeRegistry.IsSupported(clrType));
        }

        [Fact]
        public void 枚举_按整数处理()
        {
            Assert.True(TypeRegistry.IsSupported(typeof(DayOfWeek)));
        }

        [Fact]
        public void 可空类型_剥皮后可解析()
        {
            Assert.True(TypeRegistry.IsSupported(typeof(int?)));
            Assert.True(TypeRegistry.IsSupported(typeof(Guid?)));
        }

        [Theory]
        [InlineData(typeof(char))]
        [InlineData(typeof(IntPtr))]
        [InlineData(typeof(object))]
        public void 白名单外类型_不可解析(Type clrType)
        {
            // 白名单制的意义：表外类型显式失败，不做隐式转换猜测。
            // ⚠️ D180 / D182 / D184 / P37 陆续把 TimeSpan / DateTimeOffset / DateOnly / TimeOnly /
            //    uint / ulong / byte / sbyte / ushort 收进白名单（见正向断言），故反例改用
            //    char / IntPtr / object —— 这几个没有任何跨方言的公共载体。
            Assert.False(TypeRegistry.IsSupported(clrType));
        }

        [Fact]
        public void 无符号整数_D184起在白名单内()
        {
            // 正向钉住：uint 的载体是 long（bigint / NUMBER(19) / INTEGER），不是 DbType.UInt32。
            Assert.True(TypeRegistry.IsSupported(typeof(uint)));
            Assert.True(TypeRegistry.IsSupported(typeof(uint?)));

            System.Data.DbType resolved;
            Assert.True(TypeRegistry.TryResolve(typeof(uint), out resolved));
            Assert.Equal(System.Data.DbType.Int64, resolved);
        }

        [Fact]
        public void 时长与带偏移时间_D180起在白名单内()
        {
            // 正向钉住：白名单新增两项后，反例不能再拿它们当「不支持」的例子。
            Assert.True(TypeRegistry.IsSupported(typeof(TimeSpan)));
            Assert.True(TypeRegistry.IsSupported(typeof(DateTimeOffset)));
            Assert.True(TypeRegistry.IsSupported(typeof(TimeSpan?)));
        }
    }
}
