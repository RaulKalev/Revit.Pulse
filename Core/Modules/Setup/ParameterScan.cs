using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse.Core.Modules.Setup
{
    /// <summary>One parameter as the elements of a category have it.</summary>
    public sealed class ScannedParameter
    {
        public string Name { get; internal set; }

        /// <summary>How many of the scanned elements have a value in it, their own or their type's.</summary>
        public int Filled { get; internal set; }

        /// <summary>The first value found, for recognising the parameter.</summary>
        public string Example { get; internal set; }

        /// <summary>True when only the types have it: a value there is shared by all elements of the type.</summary>
        public bool IsOnType { get; internal set; }

        /// <summary>True when the elements themselves have it and Pulse may write in it.</summary>
        public bool IsWritable { get; internal set; }
    }

    /// <summary>A Revit category with the number of elements the model has in it.</summary>
    public sealed class ScannedCategory
    {
        public string Name { get; set; }
        public int Count { get; set; }
    }

    /// <summary>
    /// What the elements of one Revit category have for parameters. The parameters window offers these, so that nobody has
    /// to know a parameter's name by heart.
    /// </summary>
    public sealed class ParameterScan
    {
        /// <summary>An example longer than this is cut.</summary>
        private const int LongestExample = 40;

        private readonly Dictionary<string, ScannedParameter> _parameters =
            new Dictionary<string, ScannedParameter>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _filledHere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public ParameterScan(string category)
        {
            Category = category ?? string.Empty;
        }

        public string Category { get; }

        /// <summary>False when Revit has no category with this name.</summary>
        public bool CategoryExists { get; set; }

        /// <summary>How many elements the category has in the model.</summary>
        public int ElementCount { get; set; }

        /// <summary>How many of them were read. Less than <see cref="ElementCount"/> in a very large model.</summary>
        public int ScannedCount { get; private set; }

        /// <summary>The categories worth choosing from, those with most elements first.</summary>
        public IReadOnlyList<ScannedCategory> Categories { get; set; } = Array.Empty<ScannedCategory>();

        /// <summary>The parameters with a value on most elements first, then by name.</summary>
        public IReadOnlyList<ScannedParameter> Parameters => _parameters.Values
            .OrderByDescending(parameter => parameter.Filled)
            .ThenBy(parameter => parameter.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        public ScannedParameter Find(string name)
        {
            ScannedParameter found;
            return !string.IsNullOrWhiteSpace(name) && _parameters.TryGetValue(name.Trim(), out found) ? found : null;
        }

        /// <summary>Starts the next element. Its parameters follow with <see cref="Add"/>, its own before its type's.</summary>
        public void BeginElement()
        {
            ScannedCount++;
            _filledHere.Clear();
        }

        public void Add(string name, string value, bool isOnType, bool isWritable)
        {
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith("_", StringComparison.Ordinal)) return;
            name = name.Trim();

            ScannedParameter parameter;
            if (!_parameters.TryGetValue(name, out parameter))
            {
                parameter = new ScannedParameter { Name = name, Example = string.Empty, IsOnType = isOnType };
                _parameters[name] = parameter;
            }
            if (!isOnType)
            {
                parameter.IsOnType = false;
                parameter.IsWritable |= isWritable;
            }

            if (string.IsNullOrWhiteSpace(value) || !_filledHere.Add(name)) return;
            parameter.Filled++;
            if (parameter.Example.Length == 0) parameter.Example = Shortened(value);
        }

        private static string Shortened(string value)
        {
            value = string.Join(" ", value.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            return value.Length <= LongestExample ? value : value.Substring(0, LongestExample - 1).TrimEnd() + "\u2026";
        }
    }
}
