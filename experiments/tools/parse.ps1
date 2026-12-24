# Takes PowerShell commands apart for commands.py: one JSON string a line in (ASCII), one JSON object a line out (UTF-8).
# Only the language's own parser is used, so nothing of what comes in is ever run.
$ErrorActionPreference = 'Stop'
$out = [Console]::OpenStandardOutput()
$alias = @{}
Get-Alias | ForEach-Object { $alias[$_.Name] = $_.Definition }

function Resolve-Name($n) { if ($n -and $alias.ContainsKey($n)) { $alias[$n] } else { $n } }

# What an expression is worth, as far as it can be told without running it.
function Get-Worth($e) {
  $r = @{ k = 'dyn'; raw = $e.Extent.Text }
  switch ($e.GetType().Name) {
    'StringConstantExpressionAst' { $r.k = 'const'; $r.s = $e.Value }
    'ConstantExpressionAst' { $r.k = 'const'; $r.s = $e.Extent.Text }
    'VariableExpressionAst' { $r.k = if ($e.Splatted) { 'splat' } else { 'var' }; $r.s = $e.VariablePath.UserPath }
    'ScriptBlockExpressionAst' { $r.k = 'block' }
    'ArrayLiteralAst' { $r.k = 'list'; $r.items = @($e.Elements | ForEach-Object { Get-Worth $_ }) }
    'ExpandableStringExpressionAst' {
      if (-not @($e.NestedExpressions | Where-Object { $_ -isnot [Management.Automation.Language.VariableExpressionAst] }).Count) {
        $r.k = 'expand'; $r.s = $e.Value; $r.vars = @($e.NestedExpressions | ForEach-Object { $_.VariablePath.UserPath })
      }
    }
  }
  $r
}

function Get-Parts($src) {
  $errors = $null; $tokens = $null
  $ast = [Management.Automation.Language.Parser]::ParseInput($src, [ref]$tokens, [ref]$errors)
  if ($errors.Count) { return @{ error = "$($errors[0].Extent.StartLineNumber):$($errors[0].Extent.StartColumnNumber) $($errors[0].Message)" } }
  $commands = New-Object Collections.ArrayList; $files = New-Object Collections.ArrayList; $calls = New-Object Collections.ArrayList
  $sets = New-Object Collections.ArrayList; $drives = New-Object Collections.ArrayList; $types = New-Object Collections.ArrayList
  $strings = New-Object Collections.ArrayList; $odd = New-Object Collections.ArrayList; $hash = $false
  foreach ($n in $ast.FindAll({ $true }, $true)) {
    switch -Regex ($n.GetType().Name) {
      '^CommandAst$' {
        $line = @($n.Parent.PipelineElements); $before = New-Object Collections.ArrayList
        foreach ($x in $line) {
          if ($x -eq $n) { break }
          [void]$before.Add($(if ($x -is [Management.Automation.Language.CommandAst]) { [string](Resolve-Name $x.GetCommandName()) } else { '' }))
        }
        $given = New-Object Collections.ArrayList
        foreach ($x in @($n.CommandElements | Select-Object -Skip 1)) {
          if ($x -is [Management.Automation.Language.CommandParameterAst]) {
            $a = @{ p = $x.ParameterName; raw = $x.Extent.Text }
            if ($x.Argument) { $a.v = Get-Worth $x.Argument }
          } else { $a = @{ v = Get-Worth $x; raw = $x.Extent.Text } }
          [void]$given.Add($a)
        }
        $said = $n.GetCommandName()
        [void]$commands.Add(@{
          said = $said; name = Resolve-Name $said; worth = Get-Worth $n.CommandElements[0]; op = [string]$n.InvocationOperator
          args = $given; before = $before
          first = ($line.Count -eq 1 -and $n.Parent.Parent -eq $ast.EndBlock -and $ast.EndBlock.Statements[0] -eq $n.Parent)
        })
        break
      }
      '^FileRedirectionAst$' { if ($n.Location.Extent.Text -ne '$null') { [void]$files.Add($n.Location.Extent.Text) }; break }
      '^(InvokeMemberExpressionAst|BaseCtorInvokeMemberExpressionAst)$' {
        [void]$calls.Add($(if ($n.Member -is [Management.Automation.Language.StringConstantExpressionAst]) { $n.Member.Value } else { '' })); break
      }
      '^AssignmentStatementAst$' {
        $left = $n.Left; $right = $n.Right; $plain = $n.Operator -eq 'Equals'
        if ($left -is [Management.Automation.Language.ConvertExpressionAst]) { $left = $left.Child; $plain = $false }
        if ($right -is [Management.Automation.Language.PipelineAst] -and $right.PipelineElements.Count -eq 1) { $right = $right.PipelineElements[0] }
        $s = @{ raw = $n.Left.Extent.Text }
        if ($left -is [Management.Automation.Language.VariableExpressionAst] -and -not $left.VariablePath.IsDriveQualified) { $s.var = $left.VariablePath.UserPath }
        if ($plain -and $right -is [Management.Automation.Language.CommandExpressionAst]) { $s.v = Get-Worth $right.Expression }
        [void]$sets.Add($s); break
      }
      '^ForEachStatementAst$' { [void]$sets.Add(@{ var = $n.Variable.VariablePath.UserPath; raw = '' }); break }
      '^VariableExpressionAst$' { if ($n.VariablePath.IsDriveQualified) { [void]$drives.Add($n.VariablePath.UserPath) }; break }
      '^(ConvertExpressionAst|TypeExpressionAst)$' {
        [void]$types.Add($(if ($n -is [Management.Automation.Language.TypeExpressionAst]) { $n.TypeName.FullName } else { $n.Type.TypeName.FullName })); break
      }
      '^(StringConstantExpressionAst|ExpandableStringExpressionAst)$' { [void]$strings.Add($n.Value); break }
      '^HashtableAst$' { $hash = $true; break }
      '^UnaryExpressionAst$' {
        if ([string]$n.TokenKind -match 'PlusPlus|MinusMinus' -and $n.Child -isnot [Management.Automation.Language.VariableExpressionAst]) { [void]$odd.Add('member change') }; break
      }
      'FunctionDefinition|TypeDefinition|UsingStatement|Configuration|Trap|DataStatement|DynamicKeyword|ParamBlock|^AttributeAst$' { [void]$odd.Add($n.GetType().Name); break }
    }
  }
  @{ error = ''; commands = $commands; files = $files; calls = $calls; sets = $sets; drives = $drives; types = $types; strings = $strings; odd = $odd; hash = $hash }
}

while ($null -ne ($line = [Console]::In.ReadLine())) {
  try { $r = Get-Parts ([string](ConvertFrom-Json $line)) } catch { $r = @{ failed = [string]$_ } }
  $b = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $r -Depth 14 -Compress) + "`n")
  $out.Write($b, 0, $b.Length); $out.Flush()
}
