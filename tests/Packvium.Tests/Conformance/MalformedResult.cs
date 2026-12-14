using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Packvium.Serialization;

namespace Packvium.Tests.Conformance;

/// <summary>
/// One case of <c>conformance/execution/malformed.json</c>: the base golden with the case's
/// edits applied, as the tag's <c>conformance/execution/run.py</c> applies them. A path is a list
/// of object keys and list indexes; an edit sets its <c>value</c> or, with <c>delete</c>, removes
/// the member.
/// </summary>
internal static class MalformedResult
{
    public static JsonObject Apply(JsonObject golden, JsonObject testCase) =>
        (JsonObject)((JsonArray)testCase.Require("edits")).Items.Cast<JsonObject>()
            .Aggregate((JsonValue)golden, (result, edit) => Edit(result, [.. ((JsonArray)edit.Require("path")).Items], edit));

    private static JsonValue Edit(JsonValue node, ReadOnlySpan<JsonValue> path, JsonObject edit)
    {
        var last = path.Length == 1;
        return (node, path[0]) switch
        {
            (JsonObject members, JsonString key) when last && IsDelete(edit) =>
                new JsonObject(members.Members.Where(member => member.Key != key.Value)),
            (JsonObject members, JsonString key) => members.With(key.Value,
                last ? edit.Require("value") : Edit(members.Require(key.Value), path[1..], edit)),
            (JsonArray list, JsonInteger index) when last && IsDelete(edit) => new JsonArray(list.Items.RemoveAt((int)index.Value)),
            (JsonArray list, JsonInteger index) => new JsonArray(list.Items.SetItem((int)index.Value,
                last ? edit.Require("value") : Edit(list.Items[(int)index.Value], path[1..], edit))),
            _ => throw new InvalidOperationException($"a malformed case's path step {path[0]} does not fit {node.GetType().Name}"),
        };
    }

    private static bool IsDelete(JsonObject edit) => edit.Get("delete") is JsonBool { Value: true };
}
