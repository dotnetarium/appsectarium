namespace Appsectarium;

internal sealed partial class JavaDocument
{
    private bool FixedSqlConstant(int use, FixedSqlAnalysis analysis)
    {
        if (Lookup(use) != null || SqlNameCanBeShadowed(use) || --analysis.Budget < 0) return false;
        string member;
        JavaDocument target;
        int owner;
        if (Kind(use) == "identifier")
        {
            member = Text(use);
            var imports = staticImports.Where(import => ShortName(import) == member).Take(2).ToArray();
            if (imports is not [string imported] || !SqlConstantQualifierIsUnshadowed(use, member, analysis) ||
                project.Find(imported[..imported.LastIndexOf('.')]) is not {} type) return false;
            (target, owner) = (type.Document, type.Node);
        }
        else if (Kind(use) == "field_access" && Field(use, "object") is int qualifier && Kind(qualifier) == "identifier")
        {
            member = FieldText(use, "field");
            string name = Text(qualifier);
            if (Lookup(qualifier) != null || SqlNameCanBeShadowed(qualifier) ||
                staticImports.Any(import => ShortName(import) == name || ShortName(import) == "*") ||
                !SqlConstantQualifierIsUnshadowed(qualifier, name, analysis)) return false;
            owner = SqlLexicalType(name, qualifier);
            target = this;
            if (owner < 0)
            {
                if (DeclaresAt(name, qualifier) || imports.Count(import => ShortName(import) == name) > 1 ||
                    project.Find(TypeReference(name)) is not {} type) return false;
                (target, owner) = (type.Document, type.Node);
            }
        }
        else return false;

        int field = target.SqlConstantDeclaration(owner, member, project, ref analysis.Budget);
        if (field < 0) return false;
        int declaration = target.tree[field].Parent;
        if (target.Package != Package && (!target.HasModifier(owner, "public") ||
            target.Kind(declaration) != "constant_declaration" && !target.HasModifier(declaration, "public"))) return false;
        if (target.HasModifier(declaration, "private") && (target != this ||
            tree.Ancestors(use).LastOrDefault(n => TypeDeclaration(Kind(n)), -1) !=
            tree.Ancestors(owner).Prepend(owner).LastOrDefault(n => TypeDeclaration(Kind(n)), -1))) return false;
        if (target.RepositoryQueryText(target.Field(field, "value"), forProof: true) is not {} value) return false;
        (analysis.Definitions ??= []).Add(new("query", "semantic_definition", target.Location(field), value, []));
        return true;
    }

    private bool SqlConstantQualifierIsUnshadowed(int use, string name, FixedSqlAnalysis analysis)
    {
        if (tree.Ancestors(use).Any(n => SqlTypeParameter(n, name) ||
            Kind(n) == "class_body" && !TypeDeclaration(Kind(tree[n].Parent)))) return false;
        for (int owner = SqlOwner(use); owner >= 0; owner = SqlOwner(owner))
            if (SqlDeclaresValue(owner, name) ||
                !SqlInheritedNameIsUnshadowed(owner, name, project, 16, ref analysis.Budget, includeFields: true)) return false;
        return true;
    }

    private bool SqlDeclaresMember(int owner, string name, bool includeFields) =>
        Named(Field(owner, "body")).Any(member => TypeDeclaration(Kind(member)) && FieldText(member, "name") == name) ||
        includeFields && SqlDeclaresValue(owner, name);

    private bool SqlDeclaresValue(int owner, string name) => RecordComponent(owner, name) ||
        Named(Field(owner, "body")).SelectMany(member => Kind(member) == "enum_body_declarations" ? Named(member) : [member])
            .Any(member => Kind(member) == "enum_constant" && FieldText(member, "name") == name ||
                Kind(member) is ("field_declaration" or "constant_declaration") &&
                Named(member).Any(child => Kind(child) == "variable_declarator" && FieldText(child, "name") == name));

    private int SqlConstantDeclaration(int owner, string member, JavaProject context, ref int budget)
    {
        var fields = Named(Field(owner, "body")).Where(n => Kind(n) is "field_declaration" or "constant_declaration")
            .SelectMany(Named).Where(n => Kind(n) == "variable_declarator" && FieldText(n, "name") == member).Take(2).ToArray();
        if (fields is not [int field] || !Valid(field) || writes.ContainsKey(Field(field, "name"))) return -1;
        int declaration = tree[field].Parent;
        if (Kind(declaration) != "constant_declaration" && (!HasModifier(declaration, "static") || !HasModifier(declaration, "final"))) return -1;
        return SqlStringType(declaration, context, ref budget) ? field : -1;
    }

    private bool SqlStringType(int declaration, JavaProject context, ref int budget)
    {
        string type = FieldText(declaration, "type");
        if (type == "java.lang.String") return true;
        if (type != "String" || !TypeMatches(type, "java.lang.String", declaration, context.TypeNames) ||
            staticImports.Any(import => ShortName(import) == type) ||
            tree.Ancestors(declaration).Any(n => SqlTypeParameter(n, type))) return false;
        for (int enclosing = SqlOwner(declaration); enclosing >= 0; enclosing = SqlOwner(enclosing))
            if (!SqlInheritedNameIsUnshadowed(enclosing, type, context, 16, ref budget)) return false;
        return true;
    }
}
