using System.CodeDom;
using System.Text.RegularExpressions;

namespace XmlSchemaClassGenerator;

/// <summary>
/// CodeDom can't express the C# <c>required</c> modifier, so members are marked with a placeholder
/// attribute which is turned into the modifier when the code is written.
/// </summary>
internal static class RequiredModifier
{
    private const string Marker = "XscgenRequiredModifier";

    private static readonly Regex MarkedMember = new($@"^[ \t]*\[{Marker}\(\)\]\r?\n([ \t]*public )", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// Marks a member as required. Must be called after all other attributes have been added.
    /// </summary>
    public static void AddTo(CodeTypeMember member, GeneratorConfiguration configuration)
    {
        if (configuration.GenerateRequiredModifier)
            member.CustomAttributes.Add(new CodeAttributeDeclaration(Marker));
    }

    public static string Apply(string code) => MarkedMember.Replace(code, "$1required ");
}
