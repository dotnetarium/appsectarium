namespace Appsectarium;

internal sealed partial class GoDocument
{
    private void CollectMongoFilter(Call call)
    {
        int filter = call.Arg(call.Method == "Distinct" ? 2 : 1), dynamicKey = -1;
        int shape = MongoFilterShape(filter, 0, ref dynamicKey);
        bool replacement = call.Method is "FindOneAndReplace" or "ReplaceOne";
        int update = call.Method is "FindOneAndUpdate" or "UpdateOne" or "UpdateMany" or
            "FindOneAndReplace" or "ReplaceOne" ? call.Arg(2) : -1;
        int updateKey = -1;
        int updateShape = update >= 0 ? MongoFilterShape(update, 0, ref updateKey,
            updateRoot: !replacement, replacementRoot: replacement) : -1;
        int distinctField = call.Method == "Distinct" ? call.Arg(1) : -1;
        bool fixedField = distinctField < 0 || FixedQuery(distinctField, 0);
        bool fixedShape = shape >= 0 && (update < 0 || updateShape >= 0) && fixedField;
        List<string> tags = ["database", "mongodb"];
        if (fixedShape) tags.AddRange(["query-role:structured-filter", "query-structure:fixed-mongo-filter"]);
        else tags.Add("review-origin:decision-critical");
        if (update >= 0) tags.Add("mongo-update");
        if (replacement) tags.Add("mongo-replacement");
        if (distinctField >= 0) tags.Add("mongo-distinct");
        var operands = Operands(("filter", filter), ("update", update), ("field", distinctField),
            ("structured_filter", fixedShape ? filter : -1),
            ("dynamic_operand", dynamicKey >= 0 ? dynamicKey : updateKey >= 0 ? updateKey :
                distinctField >= 0 && !fixedField ? distinctField : update >= 0 && updateShape < 0 ? update : filter));
        List<OperandFact> facts = [];
        if (shape >= 0) facts.Add(new("filter", "query_structure", Location(shape), Text(shape), ["fixed_mongo_filter_shape"]));
        if (updateShape >= 0) facts.Add(new("update", "query_structure", Location(updateShape), Text(updateShape), ["fixed_mongo_update_shape"]));
        if (distinctField >= 0 && fixedField) facts.Add(new("field", "query_structure", Location(distinctField), Text(distinctField), ["fixed_mongo_field_choice"]));
        if (dynamicKey >= 0) facts.Add(new("filter", "local_operand_origin", Location(dynamicKey), Text(dynamicKey), ["dynamic_mongo_key"]));
        if (updateKey >= 0) facts.Add(new("update", "local_operand_origin", Location(updateKey), Text(updateKey), ["dynamic_mongo_update_key"]));
        Synthetic(call.Node, "go-mongodb-query", "sensitive_operation", "database_query", Cwes("CWE-943"),
            [.. tags], operands, facts: facts.Count == 0 ? null : [.. facts]);
    }

    private void CollectMongoPipeline(Call call)
    {
        int pipeline = call.Arg(1);
        Synthetic(call.Node, "go-mongodb-query", "sensitive_operation", "database_query", Cwes("CWE-943"),
            ["database", "mongodb", "mongo-pipeline", "review-origin:decision-critical"],
            Operands(("pipeline", pipeline), ("dynamic_operand", pipeline)));
    }

    private void CollectMongoBulk(Call call)
    {
        int models = call.Arg(1);
        Synthetic(call.Node, "go-mongodb-query", "sensitive_operation", "database_query", Cwes("CWE-943"),
            ["database", "mongodb", "mongo-bulk", "review-origin:decision-critical"],
            Operands(("models", models), ("dynamic_operand", models)));
    }

    // BSON types alone carry no safety. Prove every key and nested value at
    // this call, and refuse aliases with another use that could mutate or escape.
    private int MongoFilterShape(int n, int depth, ref int dynamicKey, bool updateRoot = false,
        bool replacementRoot = false)
    {
        if (depth >= 8) return -1;
        n = Unwrap(n);
        if (Kind(n) == "identifier")
        {
            if (Lookup(n) is not { Scope: > 0 } binding || !Stable(binding, n, future: true) ||
                binding.Value < 0 || binding.Slot != 0 || OtherUsesOfFilter(binding, n)) return -1;
            n = Unwrap(binding.Value);
        }
        if (Kind(n) != "composite_literal") return -1;
        string? type = Type(n);
        bool map = type is "go.mongodb.org/mongo-driver/bson.M" or "go.mongodb.org/mongo-driver/bson/primitive.M" ||
            type?.StartsWith("map[string]", StringComparison.Ordinal) == true;
        bool ordered = type is "go.mongodb.org/mongo-driver/bson.D" or "go.mongodb.org/mongo-driver/bson/primitive.D";
        if (!map && !ordered) return -1;
        var entries = Children(Field(n, "body")).ToArray();
        if (entries.Length == 0) return -1;
        foreach (int entry in entries)
        {
            int pair = Kind(entry) == "literal_element" ? Children(entry).FirstOrDefault(-1) : entry;
            int key, value;
            if (map && Kind(pair) == "keyed_element")
            {
                key = Field(pair, "key");
                value = Field(pair, "value");
            }
            else if (ordered && (Kind(pair) == "literal_value" || Kind(pair) == "composite_literal" &&
                Type(pair) is "go.mongodb.org/mongo-driver/bson.E" or "go.mongodb.org/mongo-driver/bson/primitive.E"))
            {
                var fields = Children(Kind(pair) == "literal_value" ? pair : Field(pair, "body")).ToArray();
                if (fields is not [var keyField, var valueField]) return -1;
                if (Kind(keyField) == "keyed_element" && Kind(valueField) == "keyed_element" &&
                    Text(Field(keyField, "key")) == "Key" && Text(Field(valueField, "key")) == "Value")
                {
                    key = Field(keyField, "value");
                    value = Field(valueField, "value");
                }
                else if (Kind(keyField) == "literal_element" && Kind(valueField) == "literal_element")
                {
                    key = keyField;
                    value = valueField;
                }
                else return -1;
            }
            else return -1;
            if (Kind(key) == "literal_element") key = Children(key).FirstOrDefault(-1);
            if (Kind(value) == "literal_element") value = Children(value).FirstOrDefault(-1);
            string? name = String(key);
            if (name is not { Length: > 0 })
            {
                dynamicKey = key;
                return -1;
            }
            if (updateRoot && name is not ("$set" or "$setOnInsert" or "$addToSet" or "$currentDate" or
                "$inc" or "$unset" or "$push" or "$pull")) return -1;
            if (replacementRoot && name.StartsWith('$')) return -1;
            if (!updateRoot && name.StartsWith('$') && name is not ("$eq" or "$gt" or "$gte" or "$lt" or "$lte" or
                "$in" or "$nin" or "$exists" or "$and" or "$or" or "$each")) return -1;
            if (!MongoFilterValue(value, depth + 1, ref dynamicKey)) return -1;
        }
        return n;
    }

    private bool MongoFilterValue(int n, int depth, ref int dynamicKey)
    {
        if (depth >= 8) return false;
        n = Unwrap(n);
        if (Kind(n) == "literal_element") return Children(n).ToArray() is [var element] &&
            MongoFilterValue(element, depth + 1, ref dynamicKey);
        if (Kind(n) == "identifier" && MongoFilterShape(n, depth + 1, ref dynamicKey) >= 0) return true;
        if (Kind(n) is "interpreted_string_literal" or "raw_string_literal" or "int_literal" or
            "float_literal" or "true" or "false" or "nil") return true;
        if (Kind(n) == "composite_literal")
        {
            if (MongoFilterShape(n, depth + 1, ref dynamicKey) >= 0) return true;
            string? type = Type(n);
            if (type is not ("[]string" or "[]int" or "[]int64")) return false;
            foreach (int item in Children(Field(n, "body")))
                if (!MongoFilterValue(item, depth + 1, ref dynamicKey)) return false;
            return true;
        }
        if (Kind(n) == "call_expression")
        {
            var call = Site(n);
            if (MethodReceiver(call) == "net/http.Request" && call.Method is "FormValue" or "PostFormValue" or "PathValue") return true;
        }
        string? scalarType = Type(n);
        if (scalarType != null && projectContext?.ScalarStringSlice(this, scalarType) == true) return true;
        return scalarType is "string" or "bool" or "int" or "int8" or "int16" or "int32" or "int64" or
            "uint" or "uint8" or "uint16" or "uint32" or "uint64" or "float32" or "float64" or
            "[]string" or "[]int" or "[]int64" or "time.Time" or
            "go.mongodb.org/mongo-driver/bson/primitive.ObjectID" or
            "go.mongodb.org/mongo-driver/bson/primitive.Timestamp";
    }
}
