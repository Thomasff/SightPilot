# Takes PowerShell commands apart for commands.py: one JSON string a line in (ASCII), one JSON object a line out (UTF-8).
# Only the language's own parser is used, so nothing of what comes in is ever run.
$ErrorActionPreference = 'Stop'
$out = [Console]::OpenStandardOutput()
$alias = @{}
Get-Alias | ForEach-Object { $alias[$_.Name] = $_.Definition }

function Resolve-Name($n) { if ($n -and $alias.ContainsKey($n)) { $alias[$n] } else { $n } }

# The two parts of Join-Path a b, or nothing if it is called in another way.
function Get-Join($c) {
  if ($c -isnot [Management.Automation.Language.CommandAst] -or (Resolve-Name $c.GetCommandName()) -ne 'Join-Path') { return }
  $rest = @($c.CommandElements | Select-Object -Skip 1)
  $names = @($rest | Where-Object { $_ -is [Management.Automation.Language.CommandParameterAst] })
  if ($names.Count -eq 2 -and $rest.Count -eq 4 -and $rest[0] -eq $names[0] -and $rest[2] -eq $names[1] -and -not $names[0].Argument -and -not $names[1].Argument -and
      $names[0].ParameterName -eq 'Path' -and $names[1].ParameterName -eq 'ChildPath') { $rest = @($rest[1], $rest[3]) } elseif ($names.Count) { return }
  if ($rest.Count -eq 2) { (Get-Worth $rest[0]), (Get-Worth $rest[1]) }
}

# What an expression is worth, as far as it can be told without running it.
function Get-Worth($e) {
  $r = @{ k = 'dyn'; raw = $e.Extent.Text }
  switch ($e.GetType().Name) {
    'StringConstantExpressionAst' { $r.k = 'const'; $r.s = $e.Value }
    'ConstantExpressionAst' { $r.k = 'const'; $r.s = $e.Extent.Text }
    'VariableExpressionAst' { $r.k = if ($e.Splatted) { 'splat' } else { 'var' }; $r.s = $e.VariablePath.UserPath }
    'ScriptBlockExpressionAst' { $r.k = 'block' }
    'ParenExpressionAst' {
      if ($e.Pipeline -is [Management.Automation.Language.PipelineAst] -and $e.Pipeline.PipelineElements.Count -eq 1) {
        $two = @(Get-Join $e.Pipeline.PipelineElements[0]); if ($two.Count) { $r.join = $two }
      }
    }
    'ArrayLiteralAst' { $r.k = 'list'; $r.items = @($e.Elements | ForEach-Object { Get-Worth $_ }) }
    'ExpandableStringExpressionAst' {
      if (-not @($e.NestedExpressions | Where-Object { $_ -isnot [Management.Automation.Language.VariableExpressionAst] }).Count) {
        $vars = @($e.NestedExpressions | ForEach-Object { $_.VariablePath.UserPath })
        # A dollar sign that is only text could not be told from a variable.
        if (-not $vars.Count) { $r.k = 'const'; $r.s = $e.Value } elseif (-not $e.Extent.Text.Contains('`$')) { $r.k = 'expand'; $r.s = $e.Value; $r.vars = $vars }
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
  $uses = New-Object Collections.ArrayList; $into = New-Object Collections.ArrayList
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
        # Whether it may run more than once, and so after what is written behind it.
        $again = $false
        for ($up = $n.Parent; $up; $up = $up.Parent) { if ($up -is [Management.Automation.Language.LabeledStatementAst] -or $up -is [Management.Automation.Language.TrapStatementAst] -or $up -is [Management.Automation.Language.FunctionDefinitionAst] -or $up -is [Management.Automation.Language.ScriptBlockExpressionAst]) { $again = $true; break } }
        # The text it gets through the pipeline.
        $fed = $null
        if ($line.Count -gt 1 -and $line[1] -eq $n -and $line[0] -is [Management.Automation.Language.CommandExpressionAst] -and -not $line[0].Redirections.Count) { $fed = Get-Worth $line[0].Expression }
        [void]$commands.Add(@{
          said = $said; name = Resolve-Name $said; worth = Get-Worth $n.CommandElements[0]; op = [string]$n.InvocationOperator
          args = $given; before = $before; at = $n.Extent.StartOffset; end = $n.Extent.EndOffset; again = $again; fed = $fed
          first = ($line.Count -eq 1 -and $n.Parent.Parent -eq $ast.EndBlock -and $ast.EndBlock.Statements[0] -eq $n.Parent)
        })
        break
      }
      '^FileRedirectionAst$' {
        if ($n.Location.Extent.Text -ne '$null') {
          [void]$files.Add($n.Location.Extent.Text)
          $from = $n.Parent; $to = @{ to = Get-Worth $n.Location; v = $null }
          if ($from -is [Management.Automation.Language.CommandExpressionAst] -and $from.Parent.PipelineElements.Count -eq 1) { $to.v = Get-Worth $from.Expression }
          [void]$into.Add($to)
        }
        break
      }
      '^(InvokeMemberExpressionAst|BaseCtorInvokeMemberExpressionAst)$' {
        [void]$calls.Add($(if ($n.Member -is [Management.Automation.Language.StringConstantExpressionAst]) { $n.Member.Value } else { '' }))
        $with = New-Object Collections.ArrayList
        foreach ($x in $n.Arguments) { if ($x) { [void]$with.Add((Get-Worth $x)) } }
        [void]$uses.Add(@{ m = $calls[$calls.Count - 1]; args = $with; at = $n.Extent.StartOffset }); break
      }
      '^AssignmentStatementAst$' {
        $left = $n.Left; $right = $n.Right; $plain = $n.Operator -eq 'Equals'
        if ($left -is [Management.Automation.Language.ConvertExpressionAst]) { $left = $left.Child; $plain = $false }
        if ($right -is [Management.Automation.Language.PipelineAst] -and $right.PipelineElements.Count -eq 1) { $right = $right.PipelineElements[0] }
        # Where it is for certain done from then on, else -1.
        $s = @{ raw = $n.Left.Extent.Text; at = $(if ($n.Parent -eq $ast.EndBlock) { $n.Extent.EndOffset } else { -1 }) }
        if ($left -is [Management.Automation.Language.VariableExpressionAst] -and -not $left.VariablePath.IsDriveQualified) { $s.var = $left.VariablePath.UserPath }
        if ($plain -and $right -is [Management.Automation.Language.CommandExpressionAst]) { $s.v = Get-Worth $right.Expression }
        elseif ($plain) { $two = @(Get-Join $right); if ($two.Count) { $s.v = @{ k = 'dyn'; raw = $right.Extent.Text; join = $two } } }
        [void]$sets.Add($s); break
      }
      '^ForEachStatementAst$' { [void]$sets.Add(@{ var = $n.Variable.VariablePath.UserPath; raw = '' }); break }
      '^VariableExpressionAst$' { if ($n.VariablePath.IsDriveQualified) { [void]$drives.Add($n.VariablePath.UserPath) }; break }
      '^(ConvertExpressionAst|TypeExpressionAst)$' {
        [void]$types.Add($(if ($n -is [Management.Automation.Language.TypeExpressionAst]) { $n.TypeName.FullName } else { $n.Type.TypeName.FullName })); break
      }
      '^(StringConstantExpressionAst|ExpandableStringExpressionAst)$' { [void]$strings.Add($n.Value); break }
      '^HashtableAst$' { $hash = $true; break }
      '^SwitchStatementAst$' { if ([string]$n.Flags -match 'File') { [void]$odd.Add('switch -File') }; break }   # it reads a file
      '^UnaryExpressionAst$' {
        if ([string]$n.TokenKind -match 'PlusPlus|MinusMinus' -and $n.Child -isnot [Management.Automation.Language.VariableExpressionAst]) { [void]$odd.Add('member change') }; break
      }
      'FunctionDefinition|TypeDefinition|UsingStatement|Configuration|Trap|DataStatement|DynamicKeyword|ParamBlock|^AttributeAst$' { [void]$odd.Add($n.GetType().Name); break }
    }
  }
  @{ error = ''; commands = $commands; files = $files; calls = $calls; sets = $sets; drives = $drives; types = $types; strings = $strings; odd = $odd; hash = $hash; uses = $uses; into = $into }
}

while ($null -ne ($line = [Console]::In.ReadLine())) {
  try { $r = Get-Parts ([string](ConvertFrom-Json $line)) } catch { $r = @{ failed = [string]$_ } }
  $b = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $r -Depth 14 -Compress) + "`n")
  $out.Write($b, 0, $b.Length); $out.Flush()
}
