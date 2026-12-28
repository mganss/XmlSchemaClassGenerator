using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Serialization;
using Xunit;

namespace XmlSchemaClassGenerator.Tests;

public class RequiredModifierTests
{
    private const string Xsd = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<xs:schema xmlns:xs=""http://www.w3.org/2001/XMLSchema"">
  <xs:complexType name=""Amount"">
    <xs:simpleContent>
      <xs:extension base=""xs:string"">
        <xs:attribute name=""currency"" type=""xs:string""/>
      </xs:extension>
    </xs:simpleContent>
  </xs:complexType>
  <xs:complexType name=""Note"" mixed=""true""/>
  <xs:complexType name=""Label"">
    <xs:simpleContent>
      <xs:extension base=""xs:string"">
        <xs:attribute name=""lang"" type=""xs:string""/>
      </xs:extension>
    </xs:simpleContent>
  </xs:complexType>
  <xs:element name=""Order"">
    <xs:complexType>
      <xs:sequence>
        <xs:element name=""Name"" type=""xs:string""/>
        <xs:element name=""Address"" type=""xs:string"" minOccurs=""0""/>
        <xs:element name=""Count"" type=""xs:int"" minOccurs=""0""/>
        <xs:element name=""Kind"" type=""xs:string"" default=""a"" minOccurs=""0""/>
        <xs:element name=""Item"" type=""xs:string"" minOccurs=""0"" maxOccurs=""unbounded""/>
        <xs:element name=""Total"" type=""Amount"" minOccurs=""0""/>
        <xs:element name=""Note"" type=""Note"" minOccurs=""0""/>
        <xs:element name=""Label"" type=""Label"" default=""none"" minOccurs=""0""/>
      </xs:sequence>
      <xs:attribute name=""id"" type=""xs:int""/>
    </xs:complexType>
  </xs:element>
</xs:schema>";

    private static Assembly Generate(string name, Generator generator)
    {
        var output = new MemoryOutputWriter();

        generator.OutputWriter = output;
        generator.NamespaceProvider = new NamespaceProvider { GenerateNamespace = _ => "Test" };

        var path = Path.Combine("output", name + ".xsd");
        Directory.CreateDirectory("output");
        File.WriteAllText(path, Xsd);
        generator.Generate([path]);

        Assert.DoesNotContain("XscgenRequiredModifier", string.Concat(output.Content));

        return Compiler.Compile(name, [.. output.Content]);
    }

    private static string[] RequiredProperties(Assembly assembly, string type)
        => [.. assembly.GetType(type).GetProperties()
            .Where(p => p.IsDefined(typeof(RequiredMemberAttribute)))
            .Select(p => p.Name)
            .OrderBy(n => n, StringComparer.Ordinal)];

    [Fact]
    public void Nothing_is_required_by_default()
    {
        var assembly = Generate(nameof(Nothing_is_required_by_default), new Generator());

        Assert.Empty(RequiredProperties(assembly, "Test.Order"));
    }

    [Theory]
    [InlineData(CollectionSettersMode.Private, false, false, false)]
    [InlineData(CollectionSettersMode.Public, true, false, false)]
    [InlineData(CollectionSettersMode.PublicWithoutConstructorInitialization, false, true, false)]
    [InlineData(CollectionSettersMode.Init, true, false, true)]
    [InlineData(CollectionSettersMode.InitWithoutConstructorInitialization, false, true, false)]
    public void Settable_properties_are_required(CollectionSettersMode mode, bool nullables, bool dataBinding, bool shouldSerialize)
    {
        var name = $"{nameof(Settable_properties_are_required)}_{mode}";
        var assembly = Generate(name, new Generator
        {
            GenerateRequiredModifier = true,
            CollectionSettersMode = mode,
            GenerateNullables = nullables,
            EnableDataBinding = dataBinding,
            UseShouldSerializePattern = shouldSerialize,
            EnableNullableReferenceAttributes = true,
        });

        string[] expected = ["Address", "Count", "Id", "Name", "Note", "Total"];

        if (mode != CollectionSettersMode.Private)
            expected = [.. expected.Append("Item").OrderBy(n => n, StringComparer.Ordinal)];

        Assert.Equal(expected, RequiredProperties(assembly, "Test.Order"));
        Assert.Equal(["Currency", "Value"], RequiredProperties(assembly, "Test.Amount"));
        Assert.Equal(["Value"], RequiredProperties(assembly, "Test.Note"));

        // Label is instantiated by generated code to represent a default value
        Assert.Empty(RequiredProperties(assembly, "Test.Label"));

        var serializer = new XmlSerializer(assembly.GetType("Test.Order"));
        var order = serializer.Deserialize(new StringReader("<Order id=\"1\"><Name>n</Name></Order>"));
        var writer = new StringWriter();
        serializer.Serialize(writer, order);

        Assert.Contains("<Name>n</Name>", writer.ToString());
        Assert.DoesNotContain("<Address", writer.ToString());
    }
}
