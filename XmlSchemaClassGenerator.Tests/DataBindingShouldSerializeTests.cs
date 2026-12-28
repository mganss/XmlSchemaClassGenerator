using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Xml.Serialization;
using Xunit;

namespace XmlSchemaClassGenerator.Tests;

public class DataBindingShouldSerializeTests
{
    private const string Xsd = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<xs:schema xmlns:xs=""http://www.w3.org/2001/XMLSchema"">
  <xs:simpleType name=""Kind"">
    <xs:restriction base=""xs:string"">
      <xs:enumeration value=""A""/>
      <xs:enumeration value=""B""/>
    </xs:restriction>
  </xs:simpleType>
  <xs:element name=""Order"">
    <xs:complexType>
      <xs:sequence>
        <xs:element name=""Count"" type=""xs:int"" minOccurs=""0""/>
        <xs:element name=""Kind"" type=""Kind"" minOccurs=""0""/>
      </xs:sequence>
    </xs:complexType>
  </xs:element>
</xs:schema>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Optional_value_type_elements_stay_nullable_with_data_binding(bool nullables)
    {
        var name = $"{nameof(Optional_value_type_elements_stay_nullable_with_data_binding)}_{nullables}";
        var output = new MemoryOutputWriter();
        var generator = new Generator
        {
            OutputWriter = output,
            NamespaceProvider = new NamespaceProvider { GenerateNamespace = _ => "Test" },
            EnableDataBinding = true,
            UseShouldSerializePattern = true,
            GenerateNullables = nullables,
            CollectionSettersMode = CollectionSettersMode.InitWithoutConstructorInitialization,
        };

        var path = Path.Combine("output", name + ".xsd");
        Directory.CreateDirectory("output");
        File.WriteAllText(path, Xsd);
        generator.Generate([path]);

        var type = Compiler.Compile(name, [.. output.Content]).GetType("Test.Order");
        var count = type.GetProperty("Count");
        var kind = type.GetProperty("Kind");

        Assert.Equal(typeof(int?), count.PropertyType);
        Assert.Equal(typeof(Nullable<>), kind.PropertyType.GetGenericTypeDefinition());

        var order = Activator.CreateInstance(type);
        var changed = new List<string>();
        ((INotifyPropertyChanged)order).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var serializer = new XmlSerializer(type);

        string Serialize()
        {
            using var writer = new StringWriter();
            serializer.Serialize(writer, order);
            return writer.ToString();
        }

        var unset = Serialize();
        Assert.DoesNotContain("<Count", unset);
        Assert.DoesNotContain("<Kind", unset);

        // zero is a value of its own, distinct from unset
        count.SetValue(order, 0);
        count.SetValue(order, 0);
        Assert.Single(changed);
        // without nullable adapters, XmlSerializer additionally requires the Specified flag
        type.GetProperty("CountSpecified")?.SetValue(order, true);
        Assert.Contains("<Count>0</Count>", Serialize());

        count.SetValue(order, null);
        Assert.Equal(2, changed.Count);
        Assert.DoesNotContain("<Count", Serialize());

        using var reader = new StringReader("<Order><Count>3</Count></Order>");
        var deserialized = serializer.Deserialize(reader);
        Assert.Equal(3, count.GetValue(deserialized));
        Assert.Null(kind.GetValue(deserialized));
    }
}
