using BloomYear.Infrastructure;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace BloomYear.TagHelpers;

/// <summary>
/// One labelled form field with its help and validation message: &lt;field asp-for="Title" /&gt;.
/// The control follows the type of the property (text, number, date, time, checkbox, or a list for enums and when "items" is given).
/// </summary>
[HtmlTargetElement("field", TagStructure = TagStructure.WithoutEndTag)]
public class FieldTagHelper(IHtmlGenerator html) : TagHelper
{
    [HtmlAttributeName("asp-for")] public ModelExpression For { get; set; } = null!;
    public string? Label { get; set; }
    public string? Help { get; set; }
    public string? Type { get; set; }
    public string? Placeholder { get; set; }
    public string? Autocomplete { get; set; }
    /// <summary>Makes it a text area of that many lines.</summary>
    public int Rows { get; set; }
    public string Class { get; set; } = "";
    public IEnumerable<SelectListItem>? Items { get; set; }
    /// <summary>First, empty choice of a list.</summary>
    public string? Empty { get; set; }
    public bool Autofocus { get; set; }
    [ViewContext, HtmlAttributeNotBound] public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        var type = For.ModelExplorer.Metadata.UnderlyingOrModelType;
        var optional = !For.Metadata.IsRequired && type != typeof(bool);
        var id = TagBuilder.CreateSanitizedId(ViewContext.ViewData.TemplateInfo.GetFullHtmlFieldName(For.Name), "_");
        var attrs = new Dictionary<string, object?> { ["class"] = type == typeof(bool) ? "form-check-input" : "form-control" };
        if (Placeholder != null) attrs["placeholder"] = Placeholder;
        if (Autocomplete != null) attrs["autocomplete"] = Autocomplete;
        if (Autofocus) attrs["autofocus"] = "autofocus";
        if (Help != null) attrs["aria-describedby"] = id + "-help";

        IHtmlContent control;
        if (type == typeof(bool)) control = html.GenerateCheckBox(ViewContext, For.ModelExplorer, For.Name, (bool?)For.Model, attrs);
        else if (Items != null || type.IsEnum)
        {
            attrs["class"] = "form-select";
            var items = Items ?? Enum.GetValues(type).Cast<Enum>().Select(e => new SelectListItem(e.Label(), e.ToString()));
            control = html.GenerateSelect(ViewContext, For.ModelExplorer, Empty, For.Name, items, allowMultiple: false, attrs);
        }
        else if (Rows > 0) control = html.GenerateTextArea(ViewContext, For.ModelExplorer, For.Name, Rows, 0, attrs);
        else
        {
            var number = type == typeof(int) || type == typeof(decimal);
            attrs["type"] = Type ?? (type == typeof(DateOnly) ? "date" : type == typeof(TimeOnly) ? "time" : type == typeof(DateTime) ? "datetime-local" : number ? "number" : "text");
            if (type == typeof(decimal)) attrs["step"] = "0.01";
            var format = type == typeof(DateOnly) ? "{0:yyyy-MM-dd}" : type == typeof(TimeOnly) ? "{0:HH:mm}" : type == typeof(DateTime) ? "{0:yyyy-MM-ddTHH:mm}" : type == typeof(decimal) ? "{0:0.##}" : null;
            control = (string?)attrs["type"] == "password" ? html.GeneratePassword(ViewContext, For.ModelExplorer, For.Name, null, attrs)
                : html.GenerateTextBox(ViewContext, For.ModelExplorer, For.Name, For.Model, format, attrs);
        }
        var label = html.GenerateLabel(ViewContext, For.ModelExplorer, For.Name, Label, new { @class = type == typeof(bool) ? "form-check-label" : "form-label" });
        if (optional && !ViewContext.ViewData.ContainsKey("NoOptional")) label.InnerHtml.AppendHtml(" <span class=\"optional\">optional</span>");

        output.TagName = "div";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Attributes.SetAttribute("class", $"{(type == typeof(bool) ? "form-check" : "field")} {Class}".Trim());
        if (type == typeof(bool))
        {
            output.Content.AppendHtml(control).AppendHtml(label);
            if (html.GenerateHiddenForCheckbox(ViewContext, For.ModelExplorer, For.Name) is { } hidden) output.PostElement.AppendHtml(hidden);
        }
        else output.Content.AppendHtml(label).AppendHtml(control);
        if (Help != null) { var help = new TagBuilder("div"); help.AddCssClass("form-text"); help.Attributes["id"] = id + "-help"; help.InnerHtml.Append(Help); output.Content.AppendHtml(help); }
        output.Content.AppendHtml(html.GenerateValidationMessage(ViewContext, For.ModelExplorer, For.Name, null, "span", new { @class = "field-error" }));
    }
}
