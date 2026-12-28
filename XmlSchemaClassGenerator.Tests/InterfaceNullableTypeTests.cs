using System.IO;
using System.Linq;
using Xunit;

namespace XmlSchemaClassGenerator.Tests;

public class InterfaceNullableTypeTests
{
    private const string Xsd = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<xs:schema xmlns:xs=""http://www.w3.org/2001/XMLSchema"">
  <xs:group name=""Values"">
    <xs:sequence>
      <xs:element name=""Count"" type=""xs:int"" minOccurs=""0""/>
      <xs:element name=""Nil"" type=""xs:int"" nillable=""true""/>
      <xs:element name=""OptionalNil"" type=""xs:int"" nillable=""true"" minOccurs=""0""/>
      <xs:element name=""DefaultNil"" type=""xs:decimal"" nillable=""true"" default=""1.5"" minOccurs=""0""/>
    </xs:sequence>
  </xs:group>
  <xs:attributeGroup name=""Attributes"">
    <xs:attribute name=""Id"" type=""xs:int""/>
  </xs:attributeGroup>
  <xs:element name=""Order"">
    <xs:complexType>
      <xs:group ref=""Values""/>
      <xs:attributeGroup ref=""Attributes""/>
    </xs:complexType>
  </xs:element>
</xs:schema>";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Interface_property_types_match_the_class(bool nullables, bool shouldSerialize)
    {
        var name = $"{nameof(Interface_property_types_match_the_class)}_{nullables}_{shouldSerialize}";
        var output = new MemoryOutputWriter();
        var generator = new Generator
        {
            OutputWriter = output,
            NamespaceProvider = new NamespaceProvider { GenerateNamespace = _ => "Test" },
            GenerateInterfaces = true,
            GenerateNullables = nullables,
            UseShouldSerializePattern = shouldSerialize,
        };

        var path = Path.Combine("output", name + ".xsd");
        Directory.CreateDirectory("output");
        File.WriteAllText(path, Xsd);
        generator.Generate([path]);

        // compilation fails if the class doesn't implement the interfaces
        var type = Compiler.Compile(name, [.. output.Content]).GetType("Test.Order");

        var properties = type.GetInterfaces().SelectMany(i => i.GetProperties()).ToList();
        Assert.Equal(5, properties.Count);
        Assert.All(properties, p => Assert.Equal(p.PropertyType, type.GetProperty(p.Name).PropertyType));
    }
}
