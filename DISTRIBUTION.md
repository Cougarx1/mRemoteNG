# Source and acknowledgments for mRemoteNG 1.1.1

Praetorian Systems Edition builds on [mRemoteNG](https://github.com/mRemoteNG/mRemoteNG). The [changelog](CHANGELOG.md) and [release notes](RELEASE-NOTES.md) describe the edition's changes. See the [build and installer instructions](mRemoteNGInstaller/Praetorian/README.md), [application license](COPYING.txt), [credits](CREDITS.md), [component terms](THIRD-PARTY-NOTICES.txt) and [additional notices](SUPPLEMENTAL-NOTICES.txt).

This product includes software developed by vbAccelerator ( http://vbaccelerator.com/).

## Components and source

- The application, ObjectListView source, application tests, installer project and build scripts are included here. [ObjectListView](ObjectListView/VirtualObjectListView.cs) carries GPLv3-or-later headers. The application includes GPLv2 text. Third-party terms continue to apply to the respective components.
- [VncSharpCore 1.2.1](https://www.nuget.org/packages/VncSharpCore/1.2.1) declares GPL-2.0-only. See the [1.2.1 upstream source](https://github.com/mRemoteNG/VncSharp/tree/7c640d9699a68efaefa8c2fdfcfa8516aea11e10). NuGet does not identify the exact source commit in its package metadata.
- [MySQL Connector/NET 9.7.0](https://github.com/mysql/mysql-connector-net/tree/23ae48f32ae0cbe906c05c5afa9ea160839bb771) is included under its stated terms, including the [Universal FOSS Exception](https://oss.oracle.com/licenses/universal-foss-exception/). MySQL support is still in development.
- [Windows API Code Pack](https://github.com/contre/Windows-API-Code-Pack-1.1/tree/6822150a32359aa7462f4cf86f04af129db6dcd0) and SQL Server native runtime components carry separate Microsoft distribution terms. See the component terms above.
- [AWS SDK for .NET](https://github.com/aws/aws-sdk-net/tree/24d24368dec5fcf0731b241a153b00c0c41e1711) includes the [upstream notice](https://github.com/aws/aws-sdk-net/blob/24d24368dec5fcf0731b241a153b00c0c41e1711/Notice.txt) reproduced in the additional notices.
- The application uses the inherited PuTTYNG 0.84 executable. See [PuTTYNG build tools and patches](https://github.com/mRemoteNG/PuTTYNG) and [PuTTY 0.84 base source](https://the.earth.li/~sgtatham/putty/0.84/putty-0.84.tar.gz). The precise patch revision for this binary has not been established. Its embedded license is reproduced in the additional notices.
- [Directory.Packages.props](Directory.Packages.props) lists package versions. Restore dependencies via NuGet using the build instructions.

The notices preserve upstream attributions and terms. Compatibility of the combined licenses and downstream redistribution conditions remains unresolved. Review applicable terms before redistributing.
