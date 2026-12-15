.. _variables_reference:

*******************
Variables Reference
*******************

Variables (also called parameters) can be used with External Tools to dynamically insert connection properties into commands and arguments.

Available Variables
===================

mRemoteNG supports the following variables:

%NAME%
    The display name of the connection.

%HOSTNAME%
    The hostname or IP address of the connection.

%PORT%
    The port number for the connection.

%USERNAME%
    The username configured for the connection.

%PASSWORD%
    The password configured for the connection.

%DOMAIN%
    The domain configured for the connection.

%DESCRIPTION%
    The description text of the connection.

%MACADDRESS%
    The MAC address configured for the connection.

%USERFIELD%
    The custom user field configured for the connection.

Environment Variables
======================

mRemoteNG will also expand environment variables such as %PATH% and %USERPROFILE%. If you need to use an environment
variable with the same name as an mRemoteNG variable, use \\% instead of %. The most common use of this is for the
USERNAME environment variable. %USERNAME% will be expanded to the username set in the currently selected connection.
\\%USERNAME\\% will be expanded to the value set in the USERNAME environment variable.

Preventing Variable Expansion
==============================

If you need to send a variable name to a program without mRemoteNG expanding it, use ^% instead of %.
mRemoteNG will remove the caret (^) and leave the rest unchanged.
For example, ^%USERNAME^% will be sent to the program as %USERNAME% and will not be expanded.

Rules for Variables
===================

- Variables always refer to the currently selected connection.
- Variable names are case-insensitive.
- Variables can be used in both the Filename and Arguments fields in External Tools.

External Tool Argument Safety
=============================

For non-elevated direct executables, mRemoteNG splits the argument template first,
then substitutes each value as one literal argument. Spaces and quotes in a value
cannot introduce additional arguments. A variable-only token expanding to empty
is omitted; a literal prefix such as ``--option=%USERFIELD%`` remains.
Values such as ``-v -X`` stay one argument. Put separate switches in the template.

For cmd.exe (including %ComSpec%) and .bat/.cmd targets, substituted values
containing ``& | < > ^ ( ) % ! "`` or line breaks are refused before launch.
ArgumentList quoting is not a shell security boundary. Prefer a direct executable
for values containing these characters. Template literals remain your responsibility.
This guard also applies to environment-variable fallbacks: ``%ProgramFiles(x86)%``
is refused because its expanded value contains parentheses. Environment values
are not exempted from the guard.

The guard does not protect renamed copies or links of cmd.exe,
``powershell.exe -Command``, ``wscript``, ``conhost``, or other interpreters that
parse arguments as commands. Avoid untrusted substitutions in those definitions.

Executable filenames starting or ending with any Unicode whitespace (including
non-breaking and other Unicode spaces), or ending in a dot, are refused even with
safe values or elevation enabled. Remove surrounding whitespace and trailing dots
from the tool definition. Internal spaces in valid paths are preserved. Extensionless
targets use PATHEXT and search directories in order, so an earlier batch wrapper
can be selected instead of a later .exe. Specify the executable's full path and
extension when you need a fixed target.

Executable filenames containing a double quote are also refused before resolution
or launch, including elevation. This applies after filename substitutions and to
resolved PATHEXT candidates. Remove surrounding or stray quotes, including those
added by "Copy as path". Unquoted paths containing spaces are supported; do not
add quotes around the filename. This rule applies to ordinary executables as well
as cmd and batch files, and does not change quoting in the Arguments field.

The existing ``%!USERFIELD%`` syntax explicitly disables substitution protection.
It is unsafe for untrusted values with cmd or batch targets and may execute commands.
``%-USERFIELD%`` disables only argument-splitting escaping; it does not opt out of
shell protection. For direct executables both prefixes still produce one argv value.

Elevated tools retain the legacy string-argument escaping rules: backslashes escape
quotation marks and carets escape shell metacharacters. The cmd/batch refusal also
applies before elevation. Integrated tools retain their separate existing launch path.

See Also
========

- :ref:`external_tools` - For information on using variables with External Tools
