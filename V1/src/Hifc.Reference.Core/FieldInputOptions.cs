using System;
using System.Linq;

namespace Hifc.Reference
{
    public static class FieldInputOptions
    {
        public static string[] Choices(string profileId,string propertySet,string property,string parentFunction=null)
        {
            var items=ClassificationInputs.Supports(propertySet,property)?ClassificationInputs.Choices(propertySet,property,parentFunction)
                :PlatformRules.IsActive(profileId)?PlatformRules.Choices(propertySet,property,parentFunction):new string[0];
            if(!PlatformRules.IsActive(profileId)&&PlatformRules.CanonicalPropertySet(propertySet)=="Pset_建筑技术信息属性集"&&property=="建筑类型名称")
                items=items.Concat(new[]{"厂房","办公","生活服务设施","其它设施"}).Distinct(StringComparer.Ordinal).ToArray();
            return items.Length==0?items:new[]{""}.Concat(items).ToArray();
        }
    }
}
