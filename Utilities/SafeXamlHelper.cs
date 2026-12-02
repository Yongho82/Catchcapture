using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Xml;

namespace CatchCapture.Utilities
{
    /// <summary>
    /// Validates FlowDocument XAML before passing it to XamlReader to prevent
    /// arbitrary clr-namespace / ObjectDataProvider / event-handler gadget instantiation.
    /// </summary>
    public static class SafeXamlHelper
    {
        private static readonly HashSet<string> AllowedNamespaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation",
            "http://schemas.microsoft.com/winfx/2006/xaml",
            "http://www.w3.org/XML/1998/namespace",
            ""
        };

        private static readonly HashSet<string> BlockedElements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ObjectDataProvider",
            "XmlDataProvider",
            "ResourceDictionary",
            "EventTrigger",
            "EventSetter",
            "Code",
            "FactoryMethod"
        };

        public static FlowDocument ParseFlowDocument(string xaml)
        {
            if (string.IsNullOrWhiteSpace(xaml))
                throw new ArgumentException("Empty XAML.", nameof(xaml));

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };

            // First pass: structural and namespace validation
            using (var sr = new StringReader(xaml))
            using (var reader = XmlReader.Create(sr, settings))
            {
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        if (!AllowedNamespaces.Contains(reader.NamespaceURI ?? string.Empty))
                        {
                            throw new InvalidOperationException($"Disallowed XAML namespace: {reader.NamespaceURI}");
                        }

                        if (BlockedElements.Contains(reader.LocalName))
                        {
                            throw new InvalidOperationException($"Disallowed XAML element: {reader.LocalName}");
                        }

                        if (reader.HasAttributes)
                        {
                            while (reader.MoveToNextAttribute())
                            {
                                string attrNs = reader.NamespaceURI ?? string.Empty;
                                if (!AllowedNamespaces.Contains(attrNs) &&
                                    !string.Equals(reader.Prefix, "xmlns", StringComparison.OrdinalIgnoreCase))
                                {
                                    throw new InvalidOperationException($"Disallowed XAML attribute namespace: {attrNs}");
                                }

                                string val = reader.Value ?? string.Empty;
                                if (val.Contains("clr-namespace:", StringComparison.OrdinalIgnoreCase) ||
                                    val.Contains("ObjectDataProvider", StringComparison.OrdinalIgnoreCase))
                                {
                                    throw new InvalidOperationException("Disallowed XAML directive in attribute.");
                                }

                                if (string.Equals(reader.LocalName, "FactoryMethod", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(reader.LocalName, "TypeArguments", StringComparison.OrdinalIgnoreCase))
                                {
                                    throw new InvalidOperationException($"Disallowed XAML attribute: {reader.LocalName}");
                                }
                            }
                            reader.MoveToElement();
                        }
                    }
                }
            }

            // Second pass: load safely with XamlReader usingXmlReader (no DTD/resolver)
            using (var sr2 = new StringReader(xaml))
            using (var reader2 = XmlReader.Create(sr2, settings))
            {
                var obj = XamlReader.Load(reader2);
                if (obj is FlowDocument doc)
                    return doc;

                throw new InvalidOperationException("XAML root element is not a FlowDocument.");
            }
        }
    }
}
