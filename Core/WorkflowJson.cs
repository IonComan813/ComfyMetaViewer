using System.Text.Json.Nodes;

namespace ComfyMetaViewer.Core;

/// <summary>ComfyUI 界面格式的 workflow（PNG 里的 "workflow" 字段）。</summary>
public static class WorkflowJson
{
    public static bool LooksLikeWorkflow(JsonNode? node)
        => node is JsonObject o && o["nodes"] is JsonArray && (o["links"] is not null || o["last_node_id"] is not null);

    /// <summary>只保留指定 id 的节点，以及两端都在其中的连线。</summary>
    public static JsonObject Filter(JsonObject workflow, HashSet<string> nodeIds)
    {
        var copy = (JsonObject)workflow.DeepClone();
        if (copy["nodes"] is JsonArray nodes)
        {
            var keep = new JsonArray();
            foreach (var n in nodes.ToList())
            {
                var id = n?["id"]?.ToString();
                if (id is not null && nodeIds.Contains(id))
                {
                    nodes.Remove(n);
                    keep.Add(n);
                }
            }
            copy["nodes"] = keep;
        }

        if (copy["links"] is JsonArray links)
        {
            var keep = new JsonArray();
            foreach (var l in links.ToList())
            {
                // 旧格式：[link_id, from_node, from_slot, to_node, to_slot, type]；新格式：对象
                string? from = null, to = null;
                if (l is JsonArray a && a.Count >= 5) { from = a[1]?.ToString(); to = a[3]?.ToString(); }
                else if (l is JsonObject o) { from = o["origin_id"]?.ToString(); to = o["target_id"]?.ToString(); }
                if (from is not null && to is not null && nodeIds.Contains(from) && nodeIds.Contains(to))
                {
                    links.Remove(l);
                    keep.Add(l);
                }
            }
            copy["links"] = keep;

            // 节点上指向已删除连线的引用也一并清掉，导出的 JSON 才能干净地拖回 ComfyUI
            var keptIds = new HashSet<string>(keep.Select(l => (l is JsonArray a ? a[0] : l?["id"])?.ToString() ?? ""));
            foreach (var n in copy["nodes"]!.AsArray())
            {
                if (n?["inputs"] is JsonArray ins)
                    foreach (var i in ins)
                        if (i is JsonObject io && io["link"] is { } lk && !keptIds.Contains(lk.ToString()))
                            io["link"] = null;
                if (n?["outputs"] is JsonArray outs)
                    foreach (var o in outs)
                        if (o is JsonObject oo && oo["links"] is JsonArray ls)
                        {
                            var filtered = new JsonArray();
                            foreach (var x in ls.Where(x => x is not null && keptIds.Contains(x.ToString())))
                                filtered.Add(x!.DeepClone());
                            oo["links"] = filtered;
                        }
            }
        }
        return copy;
    }
}
