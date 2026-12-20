using System.Collections.Generic;

namespace WarningIsland.Models;

/// <summary>区县选项：显示「金山区」，实际用「金山」去匹配预警里的地区名。</summary>
public sealed class DistrictOption
{
    public DistrictOption(string display)
    {
        Display = display;
        Key = display == "全市" ? "" : Strip(display);
    }

    public string Display { get; }
    public string Key { get; }

    public override string ToString() => Display;

    /// <summary>「浦东新区」->「浦东新」，「金山区」->「金山」，「长沙县」->「长沙」。</summary>
    private static string Strip(string name)
    {
        if (name.Length <= 2)
        {
            return name;
        }

        if (name.EndsWith("新区"))
        {
            return name[..^1];
        }

        if (name.EndsWith("区") || name.EndsWith("县") || name.EndsWith("市"))
        {
            return name[..^1];
        }

        return name;
    }
}

/// <summary>城市选项：显示「上海市」，匹配用「上海」；下挂该市的区县。</summary>
public sealed class CityOption
{
    public CityOption(string display, IReadOnlyList<DistrictOption> districts)
    {
        Display = display;
        Districts = districts;
        if (display.StartsWith("不限"))
        {
            Key = "";
        }
        else
        {
            Key = display.EndsWith("市") ? display[..^1] : display;
        }
    }

    public string Display { get; }
    public string Key { get; }
    public IReadOnlyList<DistrictOption> Districts { get; }

    public override string ToString() => Display;
}

/// <summary>两级地区目录：先选城市，再选这个城市的区县。</summary>
public static class CityCatalog
{
    private static readonly DistrictOption Whole = new("全市");

    public static IReadOnlyList<CityOption> All { get; } = new List<CityOption>
    {
        new("不限地区（全国）", new List<DistrictOption> { Whole }),
        new("上海市", D("黄浦区", "徐汇区", "长宁区", "静安区", "普陀区", "虹口区", "杨浦区",
            "闵行区", "宝山区", "嘉定区", "浦东新区", "金山区", "松江区", "青浦区", "奉贤区", "崇明区")),
        new("北京市", D("东城区", "西城区", "朝阳区", "丰台区", "石景山区", "海淀区", "门头沟区",
            "房山区", "通州区", "顺义区", "昌平区", "大兴区", "怀柔区", "平谷区", "密云区", "延庆区")),
        new("天津市", D("和平区", "河东区", "河西区", "南开区", "河北区", "红桥区", "东丽区",
            "西青区", "津南区", "北辰区", "武清区", "宝坻区", "滨海新区", "宁河区", "静海区", "蓟州区")),
        new("重庆市", D("渝中区", "大渡口区", "江北区", "沙坪坝区", "九龙坡区", "南岸区", "北碚区",
            "渝北区", "巴南区", "万州区", "涪陵区", "黔江区", "长寿区", "江津区", "合川区", "永川区",
            "南川区", "綦江区", "大足区", "璧山区", "铜梁区", "潼南区", "荣昌区", "开州区", "梁平区",
            "武隆区", "城口县", "丰都县", "垫江县", "忠县", "云阳县", "奉节县", "巫山县", "巫溪县",
            "石柱土家族自治县", "秀山土家族苗族自治县", "酉阳土家族苗族自治县", "彭水苗族土家族自治县")),
        new("广州市", D("荔湾区", "越秀区", "海珠区", "天河区", "白云区", "黄埔区", "番禺区",
            "花都区", "南沙区", "从化区", "增城区")),
        new("深圳市", D("福田区", "罗湖区", "南山区", "盐田区", "宝安区", "龙岗区", "龙华区",
            "坪山区", "光明区", "大鹏新区")),
        new("杭州市", D("上城区", "拱墅区", "西湖区", "滨江区", "萧山区", "余杭区", "临平区",
            "钱塘区", "富阳区", "临安区", "桐庐县", "淳安县", "建德市")),
        new("宁波市", D("海曙区", "江北区", "北仑区", "镇海区", "鄞州区", "奉化区", "余姚市",
            "慈溪市", "宁海县", "象山县")),
        new("南京市", D("玄武区", "秦淮区", "建邺区", "鼓楼区", "浦口区", "栖霞区", "雨花台区",
            "江宁区", "六合区", "溧水区", "高淳区")),
        new("苏州市", D("姑苏区", "虎丘区", "吴中区", "相城区", "吴江区", "常熟市", "张家港市",
            "昆山市", "太仓市")),
        new("无锡市", D("梁溪区", "锡山区", "惠山区", "滨湖区", "新吴区", "江阴市", "宜兴市")),
        new("成都市", D("锦江区", "青羊区", "金牛区", "武侯区", "成华区", "龙泉驿区", "青白江区",
            "新都区", "温江区", "双流区", "郫都区", "新津区", "金堂县", "大邑县", "蒲江县",
            "都江堰市", "彭州市", "邛崃市", "崇州市", "简阳市")),
        new("武汉市", D("江岸区", "江汉区", "硚口区", "汉阳区", "武昌区", "青山区", "洪山区",
            "东西湖区", "汉南区", "蔡甸区", "江夏区", "黄陂区", "新洲区")),
        new("西安市", D("新城区", "碑林区", "莲湖区", "灞桥区", "未央区", "雁塔区", "阎良区",
            "临潼区", "长安区", "高陵区", "鄠邑区", "蓝田县", "周至县")),
        new("郑州市", D("中原区", "二七区", "管城回族区", "金水区", "上街区", "惠济区", "中牟县",
            "巩义市", "荥阳市", "新密市", "新郑市", "登封市")),
        new("长沙市", D("芙蓉区", "天心区", "岳麓区", "开福区", "雨花区", "望城区", "长沙县",
            "浏阳市", "宁乡市")),
        new("青岛市", D("市南区", "市北区", "黄岛区", "崂山区", "李沧区", "城阳区", "即墨区",
            "胶州市", "平度市", "莱西市")),
        new("大连市", D("中山区", "西岗区", "沙河口区", "甘井子区", "旅顺口区", "金州区",
            "普兰店区", "瓦房店市", "庄河市", "长海县")),
        new("合肥市", D("瑶海区", "庐阳区", "蜀山区", "包河区", "长丰县", "肥东县", "肥西县",
            "庐江县", "巢湖市")),
        new("福州市", D("鼓楼区", "台江区", "仓山区", "马尾区", "晋安区", "长乐区", "闽侯县",
            "连江县", "罗源县", "闽清县", "永泰县", "平潭县", "福清市")),
        new("厦门市", D("思明区", "海沧区", "湖里区", "集美区", "同安区", "翔安区")),
        new("济南市", D("历下区", "市中区", "槐荫区", "天桥区", "历城区", "长清区", "章丘区",
            "济阳区", "莱芜区", "钢城区", "平阴县", "商河县")),
        new("沈阳市", D("和平区", "沈河区", "大东区", "皇姑区", "铁西区", "苏家屯区", "浑南区",
            "沈北新区", "于洪区", "辽中区", "康平县", "法库县", "新民市")),
        new("哈尔滨市", D("道里区", "南岗区", "道外区", "平房区", "松北区", "香坊区", "呼兰区",
            "阿城区", "双城区", "依兰县", "方正县", "宾县", "巴彦县", "木兰县", "通河县",
            "延寿县", "尚志市", "五常市")),
        new("长春市", D("南关区", "宽城区", "朝阳区", "二道区", "绿园区", "双阳区", "九台区",
            "农安县", "榆树市", "德惠市", "公主岭市")),
        new("昆明市", D("五华区", "盘龙区", "官渡区", "西山区", "东川区", "呈贡区", "晋宁区",
            "富民县", "宜良县", "石林彝族自治县", "嵩明县", "禄劝彝族苗族自治县",
            "寻甸回族彝族自治县", "安宁市")),
        new("贵阳市", D("南明区", "云岩区", "花溪区", "乌当区", "白云区", "观山湖区", "开阳县",
            "息烽县", "修文县", "清镇市")),
        new("南宁市", D("兴宁区", "青秀区", "江南区", "西乡塘区", "良庆区", "邕宁区", "武鸣区",
            "隆安县", "马山县", "上林县", "宾阳县", "横州市")),
        new("石家庄市", D("长安区", "桥西区", "新华区", "井陉矿区", "裕华区", "藁城区", "鹿泉区",
            "栾城区", "井陉县", "正定县", "行唐县", "灵寿县", "高邑县", "深泽县", "赞皇县",
            "无极县", "平山县", "元氏县", "赵县", "辛集市", "晋州市", "新乐市")),
        new("太原市", D("小店区", "迎泽区", "杏花岭区", "尖草坪区", "万柏林区", "晋源区",
            "清徐县", "阳曲县", "娄烦县", "古交市")),
        new("南昌市", D("东湖区", "西湖区", "青云谱区", "青山湖区", "新建区", "红谷滩区",
            "南昌县", "安义县", "进贤县")),
        new("兰州市", D("城关区", "七里河区", "西固区", "安宁区", "红古区", "永登县", "皋兰县",
            "榆中县")),
        new("银川市", D("兴庆区", "西夏区", "金凤区", "永宁县", "贺兰县", "灵武市")),
        new("西宁市", D("城东区", "城中区", "城西区", "城北区", "湟中区", "大通回族土族自治县",
            "湟源县")),
        new("乌鲁木齐市", D("天山区", "沙依巴克区", "新市区", "水磨沟区", "头屯河区", "达坂城区",
            "米东区", "乌鲁木齐县")),
        new("呼和浩特市", D("新城区", "回民区", "玉泉区", "赛罕区", "土默特左旗", "托克托县",
            "和林格尔县", "清水河县", "武川县")),
        new("拉萨市", D("城关区", "堆龙德庆区", "达孜区", "林周县", "当雄县", "尼木县", "曲水县",
            "墨竹工卡县")),
        new("海口市", D("秀英区", "龙华区", "琼山区", "美兰区")),
        new("三亚市", D("海棠区", "吉阳区", "天涯区", "崖州区"))
    };

    private static IReadOnlyList<DistrictOption> D(params string[] districts)
    {
        var list = new List<DistrictOption> { Whole };
        foreach (var d in districts)
        {
            list.Add(new DistrictOption(d));
        }

        return list;
    }

    /// <summary>按城市名找城市；找不到返回「不限地区」。</summary>
    public static CityOption FindCity(string? display)
    {
        var key = (display ?? "").Trim();
        foreach (var city in All)
        {
            if (string.Equals(city.Display, key, System.StringComparison.Ordinal))
            {
                return city;
            }
        }

        return All[0];
    }

    /// <summary>在城市里按区名找区；找不到返回「全市」。</summary>
    public static DistrictOption FindDistrict(CityOption city, string? display)
    {
        var key = (display ?? "").Trim();
        foreach (var d in city.Districts)
        {
            if (string.Equals(d.Display, key, System.StringComparison.Ordinal))
            {
                return d;
            }
        }

        return city.Districts[0];
    }
}

/// <summary>正文配色方案。</summary>
public enum TextColorMode
{
    /// <summary>按预警等级自动配色。</summary>
    Level,

    /// <summary>一律红色。</summary>
    Red,

    /// <summary>一律黄色。</summary>
    Yellow
}

public static class TextColorModes
{
    public static string Label(TextColorMode mode) => mode switch
    {
        TextColorMode.Red => "固定红色",
        TextColorMode.Yellow => "固定黄色",
        _ => "按预警等级（红/橙/黄/蓝）"
    };
}

/// <summary>下拉选项：配色方案。</summary>
public sealed class ColorOption
{
    public ColorOption(TextColorMode mode) => Mode = mode;

    public TextColorMode Mode { get; }

    public override string ToString() => TextColorModes.Label(Mode);
}

/// <summary>下拉选项：预警数据源。</summary>
public sealed class SourceOption
{
    public SourceOption(string value, string label)
    {
        Value = value;
        Label = label;
    }

    public string Value { get; }
    public string Label { get; }

    public override string ToString() => Label;
}

public static class SourceCatalog
{
    public static readonly IReadOnlyList<SourceOption> All = new List<SourceOption>
    {
        new("auto", "自动（推荐）"),
        new("cmg", "只用国家应急广播"),
        new("weather", "只用中国天气网"),
        new("qweather", "只用和风天气")
    };

    public static SourceOption Find(string? value)
    {
        var key = (value ?? "").Trim();
        foreach (var option in All)
        {
            if (string.Equals(option.Value, key, System.StringComparison.OrdinalIgnoreCase))
            {
                return option;
            }
        }

        return All[0];
    }
}
