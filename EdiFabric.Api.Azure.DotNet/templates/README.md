# Your EDI templates

Put the class libraries (.dll) of your EDI templates in this folder. Every .dll here is loaded when the API starts, and is copied
to the build and publish output.

Build them from the C# templates of the [EDI spec library](https://www.edifabric.com/specs/index.html) or of your custom specs in the
[EDI Spec Builder](https://www.edifabric.com/spec-builder/index.html): one class library per version or per trading partner, each
referencing the EdiFabric NuGet package. See [EDI templates](https://www.edifabric.com/docs/edifabric-net/edi-templates.html).

Templates in this folder are matched before the EdiFabric.Templates.* packages the project references, so a custom template for
a transaction and version replaces the standard one.
