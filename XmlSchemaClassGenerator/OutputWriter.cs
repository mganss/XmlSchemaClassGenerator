using System;
using System.CodeDom;
using System.CodeDom.Compiler;
using System.IO;
using System.Reflection;
using System.Text;

namespace XmlSchemaClassGenerator;

public abstract class OutputWriter
{
    protected OutputWriter()
    {
    }

    protected virtual CodeGeneratorOptions Options { get; } = new CodeGeneratorOptions
    {
        VerbatimOrder = true,
        BracingStyle = "C"
    };

    protected virtual CodeDomProvider Provider { get; } = new Microsoft.CSharp.CSharpCodeProvider();

    public abstract void Write(CodeNamespace cn);

    protected void Write(TextWriter writer, CodeCompileUnit cu)
    {
        using var buffer = new StringWriter();
        using (var sw = new SemicolonRemovalTextWriter(buffer))
        {
            Provider.GenerateCodeFromCompileUnit(cu, sw, Options);
        }

        using (writer)
        {
            writer.Write(RequiredModifier.Apply(buffer.ToString()));
        }
    }

    /// <summary>
    /// A wrapper around <see cref="TextWriter"/> that removes semicolons after a closing brace
    /// due to a bug in CodeDom and auto-properties
    /// </summary>
    private sealed class SemicolonRemovalTextWriter(TextWriter other) : TextWriter
    {
        private readonly TextWriter _other = other;

        private bool _previousWasClosingBrace;

        public override Encoding Encoding => _other.Encoding;

        public override void Write(char value)
        {
            if (!(value == ';' && _previousWasClosingBrace))
            {
                _other.Write(value);
            }

            _previousWasClosingBrace = value == '}';
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            _other?.Dispose();
        }
    }
}