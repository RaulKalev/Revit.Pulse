using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Modules;

namespace Pulse.Core.Graph
{
    /// <summary>Stable, UI-free description of one row in the topology hierarchy.</summary>
    public sealed class TopologyProjectionNode
    {
        public Node Node { get; }
        public string StableId => Node.Id;
        public string ParentId { get; }
        public string ParentLabel { get; }
        public int Depth { get; }
        public bool IsSubDevice { get; }
        public IReadOnlyList<string> ChildIds { get; }

        public TopologyProjectionNode(
            Node node,
            string parentId,
            string parentLabel,
            int depth,
            bool isSubDevice,
            IReadOnlyList<string> childIds)
        {
            Node = node ?? throw new ArgumentNullException(nameof(node));
            ParentId = parentId;
            ParentLabel = parentLabel;
            Depth = depth;
            IsSubDevice = isSubDevice;
            ChildIds = childIds ?? Array.Empty<string>();
        }
    }

    /// <summary>Immutable hierarchy projection produced once per topology refresh.</summary>
    public sealed class TopologyProjectionSnapshot
    {
        public IReadOnlyDictionary<string, TopologyProjectionNode> NodesById { get; }
        public IReadOnlyList<string> RootIds { get; }
        public IReadOnlyList<string> PreorderIds { get; }

        public TopologyProjectionSnapshot(
            IReadOnlyDictionary<string, TopologyProjectionNode> nodesById,
            IReadOnlyList<string> rootIds,
            IReadOnlyList<string> preorderIds)
        {
            NodesById = nodesById ?? new Dictionary<string, TopologyProjectionNode>();
            RootIds = rootIds ?? Array.Empty<string>();
            PreorderIds = preorderIds ?? Array.Empty<string>();
        }
    }

    /// <summary>Builds deterministic parent/child ordering without WPF or Revit dependencies.</summary>
    public static class TopologyProjectionBuilder
    {
        public static TopologyProjectionSnapshot Build(ModuleData data)
        {
            if (data == null)
                return new TopologyProjectionSnapshot(null, null, null);

            var nodeMap = data.Nodes
                .GroupBy(n => n.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
            var childMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var parentMap = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (Edge edge in data.Edges)
            {
                if (!nodeMap.ContainsKey(edge.SourceId) || !nodeMap.ContainsKey(edge.TargetId))
                    continue;
                if (!childMap.TryGetValue(edge.SourceId, out List<string> children))
                {
                    children = new List<string>();
                    childMap[edge.SourceId] = children;
                }
                if (!children.Contains(edge.TargetId)) children.Add(edge.TargetId);
                if (!parentMap.ContainsKey(edge.TargetId)) parentMap[edge.TargetId] = edge.SourceId;
            }

            foreach (List<string> children in childMap.Values)
                children.Sort((left, right) => CompareNodes(nodeMap[left], nodeMap[right]));

            var roots = nodeMap.Keys
                .Where(id => !parentMap.ContainsKey(id))
                .OrderBy(id => nodeMap[id], NodeComparer.Instance)
                .ToList();
            var projected = new Dictionary<string, TopologyProjectionNode>(StringComparer.Ordinal);
            var preorder = new List<string>(nodeMap.Count);
            var visited = new HashSet<string>(StringComparer.Ordinal);

            foreach (string rootId in roots)
                Visit(rootId, null, 0, nodeMap, childMap, projected, preorder, visited);

            // Malformed cycles or disconnected edge islands remain inspectable and deterministic.
            foreach (string id in nodeMap.Keys.OrderBy(key => nodeMap[key], NodeComparer.Instance))
            {
                if (visited.Contains(id)) continue;
                roots.Add(id);
                Visit(id, null, 0, nodeMap, childMap, projected, preorder, visited);
            }

            return new TopologyProjectionSnapshot(projected, roots, preorder);
        }

        private static void Visit(
            string id,
            string parentId,
            int depth,
            IDictionary<string, Node> nodeMap,
            IDictionary<string, List<string>> childMap,
            IDictionary<string, TopologyProjectionNode> projected,
            IList<string> preorder,
            ISet<string> visited)
        {
            if (!visited.Add(id)) return;
            Node node = nodeMap[id];
            List<string> childIds;
            if (!childMap.TryGetValue(id, out childIds)) childIds = new List<string>();
            string parentLabel = parentId != null && nodeMap.ContainsKey(parentId)
                ? nodeMap[parentId].Label
                : null;
            bool isSubDevice = parentId != null
                && nodeMap.ContainsKey(parentId)
                && nodeMap[parentId].NodeType == "Device"
                && node.NodeType == "Device";

            projected[id] = new TopologyProjectionNode(
                node, parentId, parentLabel, depth, isSubDevice, childIds.AsReadOnly());
            preorder.Add(id);
            for (int i = 0; i < childIds.Count; i++)
                Visit(childIds[i], id, depth + 1, nodeMap, childMap, projected, preorder, visited);
        }

        private static int CompareNodes(Node left, Node right)
        {
            int typeOrder = TypeOrder(left.NodeType).CompareTo(TypeOrder(right.NodeType));
            if (typeOrder != 0) return typeOrder;
            int numeric = NumericSortKey(left).CompareTo(NumericSortKey(right));
            if (numeric != 0) return numeric;
            int label = string.Compare(left.Label, right.Label, StringComparison.OrdinalIgnoreCase);
            return label != 0 ? label : string.Compare(left.Id, right.Id, StringComparison.Ordinal);
        }

        private static int TypeOrder(string nodeType) => nodeType == "SubCircuit" ? 1 : 0;

        private static int NumericSortKey(Node node)
        {
            if (node.NodeType == "SubCircuit") return int.MaxValue;
            if (node.NodeType == "Device"
                && node.Properties.TryGetValue("Address", out string address))
                return ParseFirstInteger(address);
            return ParseFirstInteger(node.Label);
        }

        private static int ParseFirstInteger(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return int.MaxValue;
            int start = -1;
            for (int i = 0; i <= text.Length; i++)
            {
                bool digit = i < text.Length && char.IsDigit(text[i]);
                if (digit && start < 0) start = i;
                if (!digit && start >= 0)
                    return int.TryParse(text.Substring(start, i - start), out int value)
                        ? value
                        : int.MaxValue;
            }
            return int.MaxValue;
        }

        private sealed class NodeComparer : IComparer<Node>
        {
            public static readonly NodeComparer Instance = new NodeComparer();
            public int Compare(Node x, Node y) => CompareNodes(x, y);
        }
    }
}
