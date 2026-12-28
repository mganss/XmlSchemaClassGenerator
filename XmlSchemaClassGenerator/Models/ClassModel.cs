using System;
using System.CodeDom;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Xml.Schema;
using System.Xml.Serialization;

namespace XmlSchemaClassGenerator;

public class ClassModel(GeneratorConfiguration configuration) : ReferenceTypeModel(configuration)
{
    public override bool IsRedefined => DerivedTypes.Exists(d => d.XmlSchemaType?.Parent is XmlSchemaRedefine);
    public bool IsAbstract { get; set; }
    public bool IsMixed { get; set; }
    public bool IsSubstitution { get; set; }
    public TypeModel BaseClass { get; set; }
    public TypeModel TextValueType { get; set; }

    /// <summary>
    /// Default for the text value of a simple-content class, taken from the default of the
    /// (only) element that uses this anonymous type.
    /// </summary>
    public string TextValueDefault { get; set; }
    public List<ClassModel> DerivedTypes { get; set; } = [];
    /// <summary>
    /// Whether generated code creates instances of this class to represent default values.
    /// </summary>
    internal bool IsInstantiatedForDefaultValue { get; set; }
    /// <summary>
    /// Code like <c>new X { Value = "a" }</c> doesn't compile if X has other required members,
    /// including inherited ones.
    /// </summary>
    internal bool CanHaveRequiredMembers
        => !IsInstantiatedForDefaultValue && !GetAllDerivedTypes().Exists(t => t.IsInstantiatedForDefaultValue);
    public override bool IsSubtype => BaseClass != null;

    public IEnumerable<ClassModel> AllBaseClasses
    {
        get
        {
            var baseClass = BaseClass as ClassModel;
            while (baseClass != null)
            {
                yield return baseClass;
                baseClass = baseClass.BaseClass as ClassModel;
            }
        }
    }

    public IEnumerable<TypeModel> AllBaseTypes
    {
        get
        {
            var baseType = BaseClass;
            while (baseType != null)
            {
                yield return baseType;
                baseType = (baseType as ClassModel)?.BaseClass;
            }
        }
    }

    public override CodeTypeDeclaration Generate()
    {
        var classDeclaration = base.Generate();

        GenerateSerializableAttribute(classDeclaration);
        GenerateTypeAttribute(classDeclaration);

        classDeclaration.IsClass = true;
        classDeclaration.IsPartial = true;
        if (Configuration.AssemblyVisible)
            classDeclaration.TypeAttributes = (classDeclaration.TypeAttributes & ~System.Reflection.TypeAttributes.VisibilityMask) | System.Reflection.TypeAttributes.NestedAssembly;

        if (IsAbstract)
            classDeclaration.TypeAttributes |= System.Reflection.TypeAttributes.Abstract;

        if (Configuration.EnableDataBinding && BaseClass is not ClassModel)
        {
            var propertyChangedEvent = new CodeMemberEvent()
            {
                Name = nameof(INotifyPropertyChanged.PropertyChanged),
                Type = TypeRef<PropertyChangedEventHandler>(),
                Attributes = MemberAttributes.Public,
            };
            classDeclaration.Members.Add(propertyChangedEvent);

            SimpleModel type = new(Configuration) { ValueType = typeof(PropertyChangedEventHandler) };
            var propertyChangedModel = new PropertyModel(Configuration, propertyChangedEvent.Name, type, this);

            Configuration.MemberVisitor(propertyChangedEvent, propertyChangedModel);

            var param = new CodeParameterDeclarationExpression(typeof(string), "propertyName = null");
            param.CustomAttributes.Add(new(TypeRef<System.Runtime.CompilerServices.CallerMemberNameAttribute>()));
            var threadSafeDelegateInvokeExpression = new CodeSnippetExpression($"{propertyChangedEvent.Name}?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName))");
            var onPropChangedMethod = new CodeMemberMethod
            {
                Name = OnPropertyChanged,
                Attributes = MemberAttributes.Family,
                Parameters = { param },
                Statements = { threadSafeDelegateInvokeExpression }
            };

            classDeclaration.Members.Add(onPropChangedMethod);
        }

        if (BaseClass != null)
        {
            if (BaseClass is ClassModel)
            {
                classDeclaration.BaseTypes.Add(BaseClass.GetReferenceFor(Namespace));

                // When a derived class has a simpleContent restriction with enum facets (TextValueType != null),
                // we generate an adapter property that allows strongly-typed access to the enum values.
                // We cannot add a new XmlText property because the XmlSerializer doesn't allow it when
                // the base class already has one. Instead, we use an [XmlIgnore] adapter property.
                if (TextValueType != null && !string.IsNullOrEmpty(Configuration.TextValuePropertyName))
                {
                    var textName = Configuration.TextValuePropertyName;
                    var enumTypeReference = TextValueType.GetReferenceFor(Namespace);
                    var nullableEnumTypeReference = new CodeTypeReference(typeof(Nullable<>));
                    nullableEnumTypeReference.TypeArguments.Add(enumTypeReference);

                    // Create the EnumValue adapter property
                    var enumValueProperty = new CodeMemberProperty
                    {
                        Name = "EnumValue",
                        Type = nullableEnumTypeReference,
                        Attributes = MemberAttributes.Public,
                        HasGet = true,
                        HasSet = true
                    };

                    // Add [XmlIgnore] attribute
                    var ignoreAttribute = AttributeDecl<XmlIgnoreAttribute>();
                    enumValueProperty.CustomAttributes.Add(ignoreAttribute);

                    // Getter: Try to parse the Value property to enum, returning null if that fails.
                    //
                    // CodeMethodReferenceExpression accepts type parameters, which causes the C# code
                    // provider to emit the generic Enum.TryParse<T> form. This is available since
                    // .NET 4.0 and works on all target frameworks, unlike the non-generic overload
                    // Enum.TryParse(Type, string, bool, out object) which only exists from .NET 5+.
                    var resultVariable = new CodeVariableDeclarationStatement(enumTypeReference, "result");

                    var tryParseMethodRef = new CodeMethodReferenceExpression(
                        new CodeTypeReferenceExpression(typeof(Enum)),
                        "TryParse",
                        enumTypeReference);

                    var tryParseCondition = new CodeMethodInvokeExpression(
                        tryParseMethodRef,
                        new CodePropertyReferenceExpression(
                            new CodeThisReferenceExpression(),
                            textName),
                        new CodePrimitiveExpression(true),
                        new CodeDirectionExpression(FieldDirection.Out, new CodeVariableReferenceExpression("result")));

                    var returnResult = new CodeMethodReturnStatement(
                        new CodeVariableReferenceExpression("result"));

                    var ifTryParse = new CodeConditionStatement(
                        tryParseCondition,
                        returnResult);

                    enumValueProperty.GetStatements.Add(resultVariable);
                    enumValueProperty.GetStatements.Add(ifTryParse);
                    enumValueProperty.GetStatements.Add(new CodeMethodReturnStatement(new CodePrimitiveExpression(null)));

                    // Setter: Value = value?.ToString(); (equivalent to, since CodeDOM has no null-conditional operator)
                    var valueNotNull = new CodeBinaryOperatorExpression(
                        new CodePropertySetValueReferenceExpression(),
                        CodeBinaryOperatorType.IdentityInequality,
                        new CodePrimitiveExpression(null));

                    var setToString = new CodeAssignStatement(
                        new CodePropertyReferenceExpression(
                            new CodeThisReferenceExpression(),
                            textName),
                        new CodeMethodInvokeExpression(
                            new CodePropertySetValueReferenceExpression(),
                            "ToString"));

                    var setToNull = new CodeAssignStatement(
                        new CodePropertyReferenceExpression(
                            new CodeThisReferenceExpression(),
                            textName),
                        new CodePrimitiveExpression(null));

                    enumValueProperty.SetStatements.Add(
                        new CodeConditionStatement(
                            valueNotNull,
                            [setToString],
                            [setToNull]));

                    var docs = new List<DocumentationModel> {
                        new() { Language = English, Text = "Gets or sets the typed value of the text content." },
                        new() { Language = German, Text = "Ruft den typisierten Wert des Textinhalts ab oder legt diesen fest." }
                    };

                    enumValueProperty.Comments.AddRange(GetComments(docs).ToArray());

                    classDeclaration.Members.Add(enumValueProperty);

                    var enumValuePropertyModel = new PropertyModel(Configuration, "EnumValue", TextValueType, this);
                    Configuration.MemberVisitor(enumValueProperty, enumValuePropertyModel);
                }
            }
            else if (!string.IsNullOrEmpty(Configuration.TextValuePropertyName))
            {
                var textName = Configuration.TextValuePropertyName;
                var enableDataBinding = Configuration.EnableDataBinding;
                var typeReference = BaseClass.GetReferenceFor(Namespace);

                var textDefaultExpression = TextValueDefault != null ? BaseClass.GetDefaultValueFor(TextValueDefault, false) : null;

                CodeMemberField backingFieldMember = null;
                if (enableDataBinding || textDefaultExpression != null)
                {
                    backingFieldMember = new CodeMemberField(typeReference, textName.ToBackingField(Configuration.PrivateMemberPrefix))
                    {
                        Attributes = MemberAttributes.Private,
                        InitExpression = textDefaultExpression
                    };
                    classDeclaration.Members.Add(backingFieldMember);
                }

                CodeMemberField text = new(typeReference, textName + PropertyModel.GetAccessors(backingFieldMember, enableDataBinding, BaseClass.GetPropertyValueTypeCode()))
                {
                    Attributes = MemberAttributes.Public,
                };

                var docs = new List<DocumentationModel> {
                    new() { Language = English, Text = "Gets or sets the text value." },
                    new() { Language = German, Text = "Ruft den Text ab oder legt diesen fest." }
                };

                var attribute = AttributeDecl<XmlTextAttribute>();
                var valuePropertyModel = new PropertyModel(Configuration, textName, BaseClass, this);

                if (textDefaultExpression != null)
                {
                    valuePropertyModel.SetDefaultValue(TextValueDefault);

                    if (textDefaultExpression is CodePrimitiveExpression or CodeFieldReferenceExpression)
                        text.CustomAttributes.Add(valuePropertyModel.CreateDefaultValueAttribute(typeReference, textDefaultExpression));
                }

                if (BaseClass is SimpleModel simpleModel)
                {
                    docs.AddRange(simpleModel.Restrictions.Select(r => new DocumentationModel { Language = English, Text = r.Description }));
                    text.CustomAttributes.AddRange(simpleModel.GetRestrictionAttributes().ToArray());

                    if (BaseClass.GetQualifiedName() is { Namespace: XmlSchema.Namespace, Name: var name } && (simpleModel.XmlSchemaType.Datatype.IsDataTypeAttributeAllowed(Configuration) ?? simpleModel.UseDataTypeAttribute))
                        attribute.Arguments.Add(new CodeAttributeArgument(nameof(XmlTextAttribute.DataType), new CodePrimitiveExpression(name)));

                    if (!simpleModel.ValueType.IsValueType
                        && Configuration.EnableNullableReferenceAttributes
                        && !simpleModel.Restrictions.OfType<MinLengthRestrictionModel>().Any(r => r.Value >= 1))
                    {
                        text.CustomAttributes.Add(new CodeAttributeDeclaration(CodeUtilities.CreateTypeReference(Attributes.AllowNull, Configuration)));
                        text.CustomAttributes.Add(new CodeAttributeDeclaration(CodeUtilities.CreateTypeReference(Attributes.MaybeNull, Configuration)));
                    }
                }

                text.Comments.AddRange(GetComments(docs).ToArray());

                text.CustomAttributes.Add(attribute);
                classDeclaration.Members.Add(text);

                Configuration.MemberVisitor(text, valuePropertyModel);

                if (textDefaultExpression == null && CanHaveRequiredMembers)
                    RequiredModifier.AddTo(text, Configuration);
            }
        }

        if (Configuration.EnableDataBinding)
        {
            classDeclaration.BaseTypes.Add(TypeRef<INotifyPropertyChanged>());
        }

        if (Configuration.EntityFramework && BaseClass is not ClassModel)
        {
            // generate key
            var keyProperty = Properties.Find(p => string.Equals(p.Name, "id", StringComparison.InvariantCultureIgnoreCase))
                ?? Properties.Find(p => p.Name.ToLowerInvariant() == Name.ToLowerInvariant() + "id");

            if (keyProperty == null)
            {
                keyProperty = new PropertyModel(Configuration, "Id", new SimpleModel(Configuration) { ValueType = typeof(long) }, this)
                {
                    Documentation = {
                        new() { Language = English, Text = "Gets or sets a value uniquely identifying this entity." },
                        new() { Language = German, Text = "Ruft einen Wert ab, der diese Entität eindeutig identifiziert, oder legt diesen fest." }
                    },
                    IsRequired = true
                };
                Properties.Insert(0, keyProperty);
            }

            keyProperty.IsKey = true;
        }

        var properties = Properties.GroupBy(x => x.Name).SelectMany(g => g.Select((p, i) => (Property: p, Index: i)).ToList());
        foreach (var (Property, Index) in properties)
        {
            if (Index > 0)
            {
                Property.Name += $"_{Index + 1}";

                if (properties.Any(q => Property.XmlSchemaName == q.Property.XmlSchemaName && q.Index < Index))
                    continue;
            }

            Property.AddMembersTo(classDeclaration, Configuration.EnableDataBinding);
        }

        if (IsMixed && (BaseClass == null || (BaseClass is ClassModel && !AllBaseClasses.Any(b => b.IsMixed)))
            && !string.IsNullOrEmpty(Configuration.TextValuePropertyName))
        {
            var propName = Configuration.TextValuePropertyName;
            var text = new CodeMemberField(typeof(string[]), propName + PropertyModel.GetAccessors()) { Attributes = MemberAttributes.Public };
            text.CustomAttributes.Add(AttributeDecl<XmlTextAttribute>());
            classDeclaration.Members.Add(text);

            var textPropertyModel = new PropertyModel(Configuration, propName, new SimpleModel(Configuration) { ValueType = typeof(string) }, this);

            Configuration.MemberVisitor(text, textPropertyModel);
            if (CanHaveRequiredMembers)
                RequiredModifier.AddTo(text, Configuration);
        }

        var customAttributes = classDeclaration.CustomAttributes;

        if (Configuration.GenerateDebuggerStepThroughAttribute)
            customAttributes.Add(AttributeDecl<DebuggerStepThroughAttribute>());

        if (Configuration.GenerateDesignerCategoryAttribute)
            customAttributes.Add(AttributeDecl<DesignerCategoryAttribute>(new CodeAttributeArgument(new CodePrimitiveExpression("code"))));

        if (RootElementName != null)
        {
            var rootAttribute = AttributeDecl<XmlRootAttribute>(
                new(new CodePrimitiveExpression(RootElementName.Name)),
                new(nameof(XmlRootAttribute.Namespace), new CodePrimitiveExpression(RootElementName.Namespace)));
            customAttributes.Add(rootAttribute);
        }

        if (!Configuration.OmitXmlIncludeAttribute)
        {
            var derivedTypes = GetAllDerivedTypes();
            foreach (var derivedType in derivedTypes.OrderBy(t => t.Name))
                customAttributes.Add(AttributeDecl<XmlIncludeAttribute>(new CodeAttributeArgument(new CodeTypeOfExpression(derivedType.GetReferenceFor(Namespace)))));
        }

        classDeclaration.BaseTypes.AddRange(Interfaces.Select(i => i.GetReferenceFor(Namespace)).ToArray());

        Configuration.TypeVisitor(classDeclaration, this);
        return classDeclaration;
    }

    public List<ClassModel> GetAllDerivedTypes()
    {
        var allDerivedTypes = new List<ClassModel>(DerivedTypes);

        foreach (var derivedType in DerivedTypes)
            allDerivedTypes.AddRange(derivedType.GetAllDerivedTypes());

        return allDerivedTypes;
    }

    public override CodeExpression GetDefaultValueFor(string defaultString, bool attribute)
    {
        var rootClass = AllBaseTypes.LastOrDefault();

        if (rootClass is SimpleModel || rootClass is EnumModel || IsMixed)
        {
            // Explicitly typed as CodeExpression[] (rather than an inline array literal argument) so the
            // call unambiguously binds to the CodeArrayCreateExpression(Type, CodeExpression[]) initializers
            // overload instead of the single-CodeExpression CodeArrayCreateExpression(Type, CodeExpression size) overload.
            CodeExpression[] mixedDefaultInitializers = [new CodePrimitiveExpression(defaultString)];

            var defaultVal = IsMixed switch
            {
                true => new CodeArrayCreateExpression(typeof(string), mixedDefaultInitializers),
                _ => rootClass.GetDefaultValueFor(defaultString, attribute)
            };
            var val = GenerateCSharpCodeFromExpression(defaultVal);
            var reference = GenerateCSharpCodeFromExpression(new CodeTypeReferenceExpression(GetReferenceFor(referencingNamespace: null)));

            return new CodeSnippetExpression($"new {reference} {{ {Configuration.TextValuePropertyName} = {val} }};");
        }

        return base.GetDefaultValueFor(defaultString, attribute);
    }
}
