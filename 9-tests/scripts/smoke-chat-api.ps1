#requires -Version 5.1
<#
  smoke-chat-api.ps1 — live-приёмка Chat MS (BC «Сообщения») по контракту
  03-ddd/BC-Messages/03-command-api.md и 04-query-api.md.

  Маршрут: /hc /messages/send /messages/recent /messages/search /messages/inbox
           /messages/last-timestamp /messages/{id}/read /messages/{id}/attachments.

  Exit code:
    0 — все проверки по контракту (green);
    1 — есть расхождения (дефекты/несоответствия контракту);
    2 — сбой самопроверки скрипта (--selftest не прошёл).

  Дисциплина @TE: у каждой проверки есть негативный кейс, а детекторы скрипта
  проверяются режимом --selftest (фиктивные ответы: «хороший» обязан дать PASS,
  «плохой» обязан дать FAIL — иначе детектор не различает нарушение).

  Примеры:
    .\smoke-chat-api.ps1                       # весь прогон против prod-туннеля
    .\smoke-chat-api.ps1 -Selftest             # только самопроверка скрипта
    .\smoke-chat-api.ps1 -BaseUrl http://127.0.0.1:8090 -To @TE -NoReplyTo
#>
[CmdletBinding()]
param(
    [string]$BaseUrl = 'http://127.0.0.1:18090',
    [string]$Product = 'Chat',
    [string]$Role = '@TE',
    [string]$To = '@TE',                      # норма AGENTS.md п.4: доставка на себя; чужой инbox не читается
    [string]$Token = '',                      # JWT (agent, product=Chat) — обязателен при AuthMode=optional/required
    [string]$Marker = '',                     # авто: TE-SMOKE-<8 hex>
    [switch]$Selftest,                        # только самопроверка детекторов
    [switch]$NoReplyTo,                       # не создавать сообщение с replyTo (D3)
    [int]$ProjectionTimeoutSec = 15
)

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
$script:Results = New-Object System.Collections.Generic.List[object]

if ([string]::IsNullOrWhiteSpace($Marker)) {
    $Marker = 'TE-SMOKE-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
}

# ---------------------------------------------------------------------------
# Transport
# ---------------------------------------------------------------------------
function Invoke-Api {
    param([string]$Method, [string]$Path, $Body = $null, [switch]$Anon)
    $headers = @{}
    if (-not $Anon -and -not [string]::IsNullOrWhiteSpace($Token)) { $headers['Authorization'] = 'Bearer ' + $Token }
    try {
        if ($Method -eq 'POST') {
            $json = $Body | ConvertTo-Json -Compress -Depth 6
            $r = Invoke-WebRequest -Uri ($BaseUrl + $Path) -Method POST -Headers $headers -Body $json `
                -ContentType 'application/json; charset=utf-8' -TimeoutSec 10 -UseBasicParsing
        } else {
            $r = Invoke-WebRequest -Uri ($BaseUrl + $Path) -Headers $headers -TimeoutSec 10 -UseBasicParsing
        }
        return [pscustomobject]@{ Code = [int]$r.StatusCode; Body = $r.Content; CorrId = $r.Headers['X-Correlation-Id']; Error = $null }
    } catch {
        if ($_.Exception.Response) {
            $resp = $_.Exception.Response
            $body = $_.ErrorDetails.Message
            if ([string]::IsNullOrEmpty($body)) {
                try {
                    $sr = New-Object System.IO.StreamReader($resp.GetResponseStream(), [System.Text.Encoding]::UTF8)
                    $body = $sr.ReadToEnd()
                } catch { $body = '' }
            }
            $corr = ''
            try { $corr = [string]$resp.Headers['X-Correlation-Id'] } catch { $corr = '' }
            return [pscustomobject]@{ Code = [int]$resp.StatusCode; Body = [string]$body; CorrId = $corr; Error = $null }
        }
        return [pscustomobject]@{ Code = 0; Body = ''; CorrId = ''; Error = $_.Exception.Message }
    }
}

function Add-Result {
    param([string]$Id, [string]$Name, [bool]$Pass, [string]$Detail, [string]$Kind = 'check')
    $script:Results.Add([pscustomobject]@{ Id = $Id; Name = $Name; Pass = $Pass; Detail = $Detail; Kind = $Kind })
}

function Wait-Until {
    param([scriptblock]$Condition, [string]$What)
    $deadline = (Get-Date).AddSeconds($ProjectionTimeoutSec)
    while ((Get-Date) -lt $deadline) {
        if (& $Condition) { return $true }
        Start-Sleep -Milliseconds 400
    }
    return $false
}

# ---------------------------------------------------------------------------
# Чистые предикаты (один экземпляр — и для проверок, и для --selftest)
# ---------------------------------------------------------------------------
function Test-IsJsonOk {
    param($Resp) # 200 + { success: true }
    if ($Resp.Code -ne 200) { return $false }
    try {
        $o = $Resp.Body | ConvertFrom-Json
        return [bool]$o.success
    } catch { return $false }
}

function Test-MarkerInBody {
    param([string]$BodyText, [string]$Needle)
    if ([string]::IsNullOrEmpty($BodyText)) { return $false }
    return $BodyText.Contains($Needle)
}

function Test-Validation400 {
    param($Resp, [string]$FieldPrefix) # 400 + reasons[] c полем FieldPrefix:
    if ($Resp.Code -ne 400) { return $false }
    try {
        $o = $Resp.Body | ConvertFrom-Json
        if (-not ($o.PSObject.Properties.Name -contains 'reasons')) { return $false }
        foreach ($r in $o.reasons) {
            if ($r -like "$FieldPrefix*") { return $true }
        }
        return $false
    } catch { return $false }
}

function Test-FourXX {
    param($Resp) # любой 4xx (для read/attachments по несуществующему id)
    return ($Resp.Code -ge 400 -and $Resp.Code -lt 500)
}

function Test-Deny403 {
    param($Resp) # адресат без права (F-2, модель BC-Access-Control §8в): код 403 (no-grant); причина может меняться (target:<->нет права) до фикса формата @BE
    return ($Resp.Code -eq 403)
}

function Test-Is401 {
    param($Resp) # аноним/неавторизованный (N-критерии, AuthMode=optional/required)
    return ($Resp.Code -eq 401)
}

function Test-No5xx {
    param($Resp)
    return ($Resp.Code -lt 500)
}

# --- S6/T-20: направление пагинации recent (чистые предикаты для проверок и selftest) ---
function Test-NewestNAsc {
    # Набор limit-выдачи == последние N ленты, по возрастанию timestamp (не первые N).
    param([string]$LimitBody, [string]$AllBody, [int]$N)
    try {
        $lim = $LimitBody | ConvertFrom-Json
        $all = $AllBody | ConvertFrom-Json
        $lt = @($lim.messages | ForEach-Object { [long]$_.timestamp })
        $at = @($all.messages | ForEach-Object { [long]$_.timestamp })
        $expect = [Math]::Min($N, $at.Count)
        if ($lt.Count -ne $expect) { return $false }
        for ($i = 1; $i -lt $lt.Count; $i++) { if ($lt[$i] -le $lt[$i - 1]) { return $false } }
        $tail = @($at | Select-Object -Last $lt.Count)
        for ($i = 0; $i -lt $lt.Count; $i++) { if ($lt[$i] -ne $tail[$i]) { return $false } }
        return $true
    } catch { return $false }
}

function Test-SameJsonSet {
    # Два ответа — один набор сообщений (по timestamp): стабильный снимок живой ленты.
    param([string]$Body1, [string]$Body2)
    try {
        $a = @(($Body1 | ConvertFrom-Json).messages | ForEach-Object { [long]$_.timestamp })
        $b = @(($Body2 | ConvertFrom-Json).messages | ForEach-Object { [long]$_.timestamp })
        if ($a.Count -ne $b.Count) { return $false }
        for ($i = 0; $i -lt $a.Count; $i++) { if ($a[$i] -ne $b[$i]) { return $false } }
        return $true
    } catch { return $false }
}

# ---------------------------------------------------------------------------
# Самопроверка детекторов (--selftest): «хороший» фиктивный ответ обязан дать
# PASS, «плохой» обязан дать FAIL. Если детектор не различает — сбой скрипта.
# ---------------------------------------------------------------------------
function Invoke-Selftest {
    $selftestOk = $true
    # H0: маркер-детектор не должен «найти» маркер в JSON без него (иначе потеря
    #     сообщения пройдёт незамеченной).
    $noMarker = '{"messages":[{"messageId":"x","text":"другой текст"}]}'
    if (Test-MarkerInBody $noMarker $Marker) { $selftestOk = $false; Add-Result 'H0' 'selftest: детектор маркера ложно срабатывает' $false 'найден маркер в JSON без маркера' 'selftest' }
    else { Add-Result 'H0' 'selftest: маркер без маркера не находится' $true '' 'selftest' }

    # H1: маркер-детектор находит маркер, когда он есть.
    $withMarker = "{`"text`":`"привет $Marker`"}"
    if (-not (Test-MarkerInBody $withMarker $Marker)) { $selftestOk = $false; Add-Result 'H1' 'selftest: детектор маркера не находит маркер' $false 'маркер есть, но не найден' 'selftest' }
    else { Add-Result 'H1' 'selftest: маркер с маркером находится' $true '' 'selftest' }

    # H2: валидация пустого текста — фиктивный 200 обязан провалить проверку
    #     (иначе «зелёный на любом тексте»).
    $fake200 = [pscustomobject]@{ Code = 200; Body = '{"success":true,"messageId":"00000000-0000-0000-0000-000000000000","reasons":[]}'; CorrId = ''; Error = $null }
    if (Test-Validation400 $fake200 'text') { $selftestOk = $false; Add-Result 'H2' 'selftest: 200 для пустого text не распознан как нарушение' $false 'пустой text вернул 200, проверка сочла валидацией' 'selftest' }
    else { Add-Result 'H2' 'selftest: 200 для пустого text распознан как нарушение' $true '' 'selftest' }
    $fake400 = [pscustomobject]@{ Code = 400; Body = '{"success":false,"messageId":"00000000-0000-0000-0000-000000000000","reasons":["text: пустой текст сообщения"]}'; CorrId = ''; Error = $null }
    if (-not (Test-Validation400 $fake400 'text')) { $selftestOk = $false; Add-Result 'H3' 'selftest: 400 с reasons[text:] не распознан' $false 'валидный 400-ответ не принят' 'selftest' }
    else { Add-Result 'H3' 'selftest: 400 с reasons[text:] распознан' $true '' 'selftest' }

    # H4: детектор 5xx различает 500 и 200.
    if (-not (Test-No5xx $fake200)) { $selftestOk = $false; Add-Result 'H4' 'selftest: 200 распознан как 5xx' $false '' 'selftest' }
    else { Add-Result 'H4' 'selftest: 200 не считается 5xx' $true '' 'selftest' }
    $fake500 = [pscustomobject]@{ Code = 500; Body = ''; CorrId = ''; Error = $null }
    if (Test-No5xx $fake500) { $selftestOk = $false; Add-Result 'H5' 'selftest: 500 не распознан' $false '' 'selftest' }
    else { Add-Result 'H5' 'selftest: 500 распознан как 5xx' $true '' 'selftest' }

    # H6/H7: обязательность correlationToken — фиктивный 200 обязан провалить
    #     (иначе «зелёный на любом тексте»), 400 с reasons[correlationToken:] — пройти.
    if (Test-Validation400 $fake200 'correlationToken') { $selftestOk = $false; Add-Result 'H6' 'selftest: 200 без correlationToken не распознан как нарушение' $false 'send без токена вернул 200, проверка сочла валидацией' 'selftest' }
    else { Add-Result 'H6' 'selftest: 200 без correlationToken распознан как нарушение' $true '' 'selftest' }
    $fake400ct = [pscustomobject]@{ Code = 400; Body = '{"success":false,"messageId":"00000000-0000-0000-0000-000000000000","reasons":["correlationToken: обязателен и не может быть пустым"]}'; CorrId = ''; Error = $null }
    if (-not (Test-Validation400 $fake400ct 'correlationToken')) { $selftestOk = $false; Add-Result 'H7' 'selftest: 400 с reasons[correlationToken:] не распознан' $false 'валидный 400-ответ не принят' 'selftest' }
    else { Add-Result 'H7' 'selftest: 400 с reasons[correlationToken:] распознан' $true '' 'selftest' }

    # H8/H9: направление recent (T-20) — корректные последние N обязаны пройти,
    #     инверсия (limit режет с начала) обязана быть распознана как нарушение.
    $all4 = '{"messages":[{"timestamp":100},{"timestamp":101},{"timestamp":102},{"timestamp":103}]}'
    $limCorrect = '{"messages":[{"timestamp":101},{"timestamp":102},{"timestamp":103}]}'
    if (-not (Test-NewestNAsc $limCorrect $all4 3)) { $selftestOk = $false; Add-Result 'H8' 'selftest: корректные последние N (T-20) не распознаны' $false '' 'selftest' }
    else { Add-Result 'H8' 'selftest: корректные последние N (T-20) распознаны' $true '' 'selftest' }
    $limInverted = '{"messages":[{"timestamp":100},{"timestamp":101},{"timestamp":102}]}'
    if (Test-NewestNAsc $limInverted $all4 3) { $selftestOk = $false; Add-Result 'H9' 'selftest: инверсия recent (первые N) не распознана' $false 'limit вернул старейшие N, проверка сочла корректной' 'selftest' }
    else { Add-Result 'H9' 'selftest: инверсия recent (первые N) распознана' $true '' 'selftest' }

    # H10/H11: детектор 403-deny (V2, адресат без права) — 403 обязан пройти, 200 — провалиться.
    $fake403t = [pscustomobject]@{ Code = 403; Body = '{"reasons":["нет права на адресат DO"]}'; CorrId = ''; Error = $null }
    if (-not (Test-Deny403 $fake403t)) { $selftestOk = $false; Add-Result 'H10' 'selftest: 403 (no-grant) не распознан' $false 'валидный 403-ответ не принят' 'selftest' }
    else { Add-Result 'H10' 'selftest: 403 (no-grant) распознан' $true '' 'selftest' }
    if (Test-Deny403 $fake200) { $selftestOk = $false; Add-Result 'H11' 'selftest: 200 не распознан как 403-deny' $false '200 принят за отказ доступа' 'selftest' }
    else { Add-Result 'H11' 'selftest: 200 не считается 403-deny' $true '' 'selftest' }

    # H12/H13: детектор доменной валидации to (V4/V6) — 400 с reasons[to:] обязан пройти, 200 — провалиться.
    $fake400to = [pscustomobject]@{ Code = 400; Body = '{"success":false,"messageId":"00000000-0000-0000-0000-000000000000","reasons":["to: адресат обязателен"]}'; CorrId = ''; Error = $null }
    if (-not (Test-Validation400 $fake400to 'to')) { $selftestOk = $false; Add-Result 'H12' 'selftest: 400 reasons[to:] не распознан' $false 'валидный 400-ответ не принят' 'selftest' }
    else { Add-Result 'H12' 'selftest: 400 reasons[to:] распознан' $true '' 'selftest' }
    if (Test-Validation400 $fake200 'to') { $selftestOk = $false; Add-Result 'H13' 'selftest: 200 не распознан как to-ошибка' $false '200 принят за валидацию to' 'selftest' }
    else { Add-Result 'H13' 'selftest: 200 не считается to-ошибкой' $true '' 'selftest' }

    # H14/H15: детектор 401 (N-критерии) — фиктивный 401 обязан пройти, 200 — провалиться.
    $fake401 = [pscustomobject]@{ Code = 401; Body = ''; CorrId = ''; Error = $null }
    if (-not (Test-Is401 $fake401)) { $selftestOk = $false; Add-Result 'H14' 'selftest: 401 не распознан' $false 'валидный 401 не принят' 'selftest' }
    else { Add-Result 'H14' 'selftest: 401 распознан' $true '' 'selftest' }
    if (Test-Is401 $fake200) { $selftestOk = $false; Add-Result 'H15' 'selftest: 200 не распознан как 401' $false '200 принят за 401' 'selftest' }
    else { Add-Result 'H15' 'selftest: 200 не считается 401' $true '' 'selftest' }

    return $selftestOk
}

# ---------------------------------------------------------------------------
# Проверки
# ---------------------------------------------------------------------------
function Test-Health {
    $r = Invoke-Api 'GET' '/hc'
    $pass = ($r.Code -eq 200 -and $r.Body -match 'Healthy')
    Add-Result 'H1' 'health: GET /hc -> 200 Healthy' $pass ('code=' + $r.Code + ' body=' + $r.Body)
}

function Test-SendPositive {
    param([string]$MsgText)
    $r = Invoke-Api 'POST' '/messages/send' @{ correlationToken = [guid]::NewGuid().ToString(); product = $Product; role = $Role; to = $To; text = $MsgText }
    $pass = (Test-IsJsonOk $r)
    $msgId = ''
    if ($pass) {
        try { $msgId = (($r.Body | ConvertFrom-Json).messageId).ToString() } catch { $msgId = '' }
        if ([string]::IsNullOrEmpty($msgId) -or $msgId -eq '00000000-0000-0000-0000-000000000000') { $pass = $false }
    }
    Add-Result 'S1' 'send: POST /messages/send -> 200 success+messageId' $pass ('code=' + $r.Code + ' body=' + $r.Body)
    return $msgId
}

function Test-Recent {
    param([string]$MsgText, [string]$MsgId)
    $found = Wait-Until -What 'recent' -Condition {
        $r = Invoke-Api 'GET' ('/messages/recent?limit=200')
        ($r.Code -eq 200) -and (Test-MarkerInBody $r.Body $MsgText)
    }
    Add-Result 'S2' 'recent: сообщение видно в /messages/recent' $found 'маркер в выдаче recent'
}

function Test-SearchByText {
    param([string]$MsgText, [string]$MsgId)
    $q = [uri]::EscapeDataString($MsgText)
    $found = Wait-Until -What 'search?text' -Condition {
        $r = Invoke-Api 'GET' ('/messages/search?text=' + $q + '&limit=20')
        ($r.Code -eq 200) -and (Test-MarkerInBody $r.Body $MsgText)
    }
    Add-Result 'S3' 'search: поиск по тексту (R-6, параметр text) находит сообщение' $found 'search?text=<маркер>'
}

function Test-Inbox {
    param([string]$MsgText, [string]$MsgId)
    if ($To -ne $Role) {
        # Норма AGENTS.md п.4: чужой инbox не читается (двигает чужой курсор).
        # Доставка иному адресату проверяется по публичной ленте (S2 recent, S3 search/to[]).
        Add-Result 'S4' 'inbox: доставка иному адресату — по публичной ленте (S2/S3)' $true ('to=' + $To + ' — self-check по своему инboxу пропущен (чужой не читается)')
        return
    }
    $q = [uri]::EscapeDataString($Role)
    $found = Wait-Until -What 'inbox' -Condition {
        $r = Invoke-Api 'GET' ('/messages/inbox?role=' + $q + '&product=' + [uri]::EscapeDataString($Product))
        ($r.Code -eq 200) -and (Test-MarkerInBody $r.Body $MsgText)
    }
    Add-Result 'S4' 'inbox: собственный (адресованное+новое, F-12; чужой инbox не читается)' $found ('inbox?role=' + $Role)
}

function Test-LastTimestamp {
    $before = (Invoke-Api 'GET' '/messages/last-timestamp')
    Start-Sleep -Milliseconds 50
    $after = (Invoke-Api 'GET' '/messages/last-timestamp')
    $b = 0L; $a = 0L
    [long]::TryParse($before.Body, [ref]$b) | Out-Null
    [long]::TryParse($after.Body, [ref]$a) | Out-Null
    $pass = ($before.Code -eq 200 -and $after.Code -eq 200 -and $a -ge $b)
    Add-Result 'S5' 'last-timestamp: метка монотонна (F-5)' $pass ('before=' + $b + ' after=' + $a)
}

function Test-NegativeSend {
    # V1 — пустой текст; V2 — невалидный адресат; V3 — превышение 32 КБ; V4 — нет to
    $r1 = Invoke-Api 'POST' '/messages/send' @{ correlationToken = [guid]::NewGuid().ToString(); product = $Product; role = $Role; to = $To; text = '   ' }
    Add-Result 'V1' 'validation: пустой text -> 400 + reasons[text:]' (Test-Validation400 $r1 'text') ('code=' + $r1.Code + ' body=' + $r1.Body)

    $r2 = Invoke-Api 'POST' '/messages/send' @{ correlationToken = [guid]::NewGuid().ToString(); product = $Product; role = $Role; to = 'DO'; text = 'текст' }
    Add-Result 'V2' 'validation: адресат вне доступа ("DO") -> 403 (no-grant по F-2, @AR 108914c1)"' (Test-Deny403 $r2) ('code=' + $r2.Code + ' body=' + $r2.Body)

    $r3 = Invoke-Api 'POST' '/messages/send' @{ correlationToken = [guid]::NewGuid().ToString(); product = $Product; role = $Role; to = $To; text = ([string]::new('a', 32769)) }
    Add-Result 'V3' 'validation: text > 32 КБ -> 400' (Test-Validation400 $r3 'text') ('code=' + $r3.Code + ' body=' + $r3.Body)

    $r4 = Invoke-Api 'POST' '/messages/send' @{ correlationToken = [guid]::NewGuid().ToString(); product = $Product; role = $Role; text = 'текст' }
    Add-Result 'V4' 'validation: нет to -> 400 + reasons[to:]' (Test-Validation400 $r4 'to') ('code=' + $r4.Code + ' body=' + $r4.Body)

    # V5 — обязательный correlationToken (ICommandToAggregate, 03-command-api; task @LM f266dbc8).
    $r5 = Invoke-Api 'POST' '/messages/send' @{ product = $Product; role = $Role; to = $To; text = 'текст' }
    Add-Result 'V5' 'validation: send без correlationToken -> 400 + reasons[correlationToken:]' (Test-Validation400 $r5 'correlationToken') ('code=' + $r5.Code + ' body=' + $r5.Body)

    # V6 — пробельный to -> 400 (доменная валидация; 44e2d26: непустой битый формат -> 403 target).
    $r6 = Invoke-Api 'POST' '/messages/send' @{ correlationToken = [guid]::NewGuid().ToString(); product = $Product; role = $Role; to = '   '; text = 'текст' }
    Add-Result 'V6' 'validation: пробельный to -> 400 + reasons[to:]' (Test-Validation400 $r6 'to') ('code=' + $r6.Code + ' body=' + $r6.Body)
    # F-2 product-цель ('Chat' → 200) НЕ включён в повторяющийся прогон: это рассылка всем ролям
    # продукта (7bcfd8c: без '@' → ALL@token) — шум на каждый прогон; live-проверка одноразовая
    # (2026-12-07: 200) + авто-тесты BE; по решению цикла может быть добавлен под флагом.
}

function Test-UnknownId4xx {
    $rand = [guid]::NewGuid()
    # R1: СВОЙ адресат + неизвестное сообщение -> 404 (RequireSelf проходит, message не найдено).
    $r1 = Invoke-Api 'POST' ('/messages/' + $rand + '/read') @{ correlationToken = [guid]::NewGuid().ToString(); addressee = $Role }
    Add-Result 'R1' 'read: неизвестное сообщение (свой addressee) -> 404' ($r1.Code -eq 404) ('code=' + $r1.Code)

    $r2 = Invoke-Api 'POST' ('/messages/' + $rand + '/attachments') @{ correlationToken = [guid]::NewGuid().ToString(); attachmentId = [guid]::NewGuid().ToString(); role = $Role }
    Add-Result 'R2' 'attachments: неизвестное сообщение -> 404' ($r2.Code -eq 404) ('code=' + $r2.Code)

    # R3 (live A-кейс, по @DO e5867141): cross-read ЧУЖОЙ role в addressee -> 403 ДО проверки сообщения.
    $foreign = '@LM'
    $r3 = Invoke-Api 'POST' ('/messages/' + $rand + '/read') @{ correlationToken = [guid]::NewGuid().ToString(); addressee = $foreign }
    Add-Result 'R3' 'auth: cross-read чужой addressee -> 403' ($r3.Code -eq 403) ('code=' + $r3.Code + ' addressee=' + $foreign)
}

function Test-AnonAuth {
    # N1-N3 (дефект «аноним-дыра optional», 2c68d93): без токена inbox/recent -> 401,
    # hc -> 200 (allowlist). Работает на стендах с AuthMode=optional/required.
    $q1 = [uri]::EscapeDataString($Role) + '&product=' + [uri]::EscapeDataString($Product)
    $a1 = Invoke-Api 'GET' ('/messages/inbox?role=' + $q1) -Anon
    Add-Result 'N1' 'auth: аноним inbox (без токена) -> 401' (Test-Is401 $a1) ('code=' + $a1.Code)
    $a2 = Invoke-Api 'GET' ('/messages/recent?limit=1&product=' + [uri]::EscapeDataString($Product)) -Anon
    Add-Result 'N2' 'auth: аноним recent -> 401' (Test-Is401 $a2) ('code=' + $a2.Code)
    $a3 = Invoke-Api 'GET' '/hc' -Anon
    Add-Result 'N3' 'auth: аноним hc -> 200 (allowlist)' ($a3.Code -eq 200) ('code=' + $a3.Code)
}

function Test-AccessGrant {
    # G1 (модель BC-Access-Control §8в): управление грантами — только LM; не-LM попытка
    # выдачи -> 403 (deny-by-default). «grant без expiresAt -> 400» требует identity
    # grant-manager (гейт @DO по @LM 8b83a021 + AccessCommandTests) — смоуком не измеряется.
    $body = @{ correlationToken = [guid]::NewGuid().ToString(); subjectProduct = $Product; subjectRole = $Role; target = '@AR@XDiary' }
    $r = Invoke-Api 'POST' '/access/read/grant' $body
    Add-Result 'G1' 'access: выдача гранта не-LM -> 403 (deny-by-default)' (Test-Deny403 $r) ('code=' + $r.Code)
}

function Test-SearchByTo {
    # R-6: поиск по адресату — обязателен по контракту.
    $q = [uri]::EscapeDataString($To)
    $r = Invoke-Api 'GET' ('/messages/search?to=' + $q + '&limit=20')
    $no5xx = Test-No5xx $r
    Add-Result 'D1' 'search: поиск по адресату to=<роль> (R-6) не падает 5xx' $no5xx ('code=' + $r.Code + ' corr=' + $r.CorrId)
    if (-not $no5xx) {
        # trace_rule (03-command-api, шапка): на 5xx обязан быть X-Correlation-Id.
        $hasCorr = (-not [string]::IsNullOrWhiteSpace($r.CorrId))
        Add-Result 'D2' 'trace: на 5xx есть X-Correlation-Id (trace_rule)' $hasCorr ('corr=' + $r.CorrId)
    } else {
        Add-Result 'D2' 'trace: X-Correlation-Id не требуется (нет 5xx)' $true '5xx не наблюдалось'
    }
}

function Test-ReplyToPassthrough {
    param([string]$ParentId)
    $txt = "$Marker replyTo-чек: родитель $ParentId"
    $r = Invoke-Api 'POST' '/messages/send' @{ correlationToken = [guid]::NewGuid().ToString(); product = $Product; role = $Role; to = $To; text = $txt; replyTo = $ParentId }
    $ok = Test-IsJsonOk $r
    $childId = ''
    if ($ok) { try { $childId = (($r.Body | ConvertFrom-Json).messageId).ToString() } catch { $childId = '' } }
    if (-not $ok) {
        Add-Result 'D3' 'replyTo: сообщение с replyTo не принято' $false ('code=' + $r.Code + ' body=' + $r.Body)
        return
    }
    $q = [uri]::EscapeDataString($txt)
    $stored = Wait-Until -What 'replyTo' -Condition {
        $rs = Invoke-Api 'GET' ('/messages/search?text=' + $q + '&limit=20')
        if ($rs.Code -ne 200) { return $false }
        $arr = $null
        try { $arr = $rs.Body | ConvertFrom-Json } catch { return $false }
        if ($arr -isnot [array]) { $arr = @($arr) }
        foreach ($m in $arr) { if ([string]$m.id -eq $childId -and [string]$m.replyTo -eq $ParentId) { return $true } }
        return $false
    }
    Add-Result 'D3' 'replyTo: replyTo сохраняется и возвращается (03-command-api)' $stored ('child=' + $childId + ' parent=' + $ParentId)
}

function Test-RecentDirection {
    # S6 (T-20): recent?limit=N возвращает последние N в хронологии, не первые.
    $pass = $false
    $detail = 'снимки нестабильны (лента живая)'
    for ($attempt = 0; $attempt -lt 3 -and -not $pass; $attempt++) {
        $lim1 = Invoke-Api 'GET' ('/messages/recent?limit=3')
        $all  = Invoke-Api 'GET' ('/messages/recent?limit=500')
        $lim2 = Invoke-Api 'GET' ('/messages/recent?limit=3')
        if ($lim1.Code -ne 200 -or $all.Code -ne 200 -or $lim2.Code -ne 200) {
            $detail = 'codes: lim1=' + $lim1.Code + ' all=' + $all.Code + ' lim2=' + $lim2.Code
            break
        }
        if (-not (Test-SameJsonSet $lim1.Body $lim2.Body)) { continue }
        $pass = Test-NewestNAsc $lim2.Body $all.Body 3
        $detail = if ($pass) { 'limit=3 == последние 3 ленты, порядок возрастания' } else { 'limit=3 НЕ равен последним 3 (инверсия или расхождение)' }
    }
    Add-Result 'S6' 'recent: limit=3 = новейшие 3 в хронологии (T-20)' $pass $detail
}

# ---------------------------------------------------------------------------
# Прогон
# ---------------------------------------------------------------------------
if ($Selftest) {
    $ok = Invoke-Selftest
    Write-Host ''
    Write-Host ('Результат самопроверки скрипта: ' + $(if ($ok) { 'OK' } else { 'СБОЙ' }))
    if (-not $ok) { exit 2 }
    exit 0
}

Write-Host ('Smoke Chat MS | base=' + $BaseUrl + ' | product=' + $Product + ' | role=' + $Role + ' | to=' + $To + ' | marker=' + $Marker)
Write-Host 'Пункт гейта G-5: изменения dsh-plugin-chat -> обязателен live-прогон доставки (plugin-delivery-gate.md, b8f63631)'
Write-Host '----------------------------------------------------------------'

Test-Health
$smokeText = "$Marker smoke-приёмка контракта: отправлено с $Role, проверить recent/search/inbox."
$smokeId = Test-SendPositive $smokeText
if ($smokeId) {
    Test-Recent $smokeText $smokeId
    Test-SearchByText $smokeText $smokeId
    Test-Inbox $smokeText $smokeId
} else {
    Add-Result 'S2' 'recent: пропущено (send не прошёл)' $false 'нет messageId'
    Add-Result 'S3' 'search: пропущено (send не прошёл)' $false 'нет messageId'
    Add-Result 'S4' 'inbox: пропущено (send не прошёл)' $false 'нет messageId'
}
Test-LastTimestamp
Test-NegativeSend
Test-RecentDirection
Test-UnknownId4xx
Test-AnonAuth
Test-AccessGrant
Test-SearchByTo
if (-not $NoReplyTo -and $smokeId) { Test-ReplyToPassthrough $smokeId } else { Add-Result 'D3' 'replyTo: пропущен (NoReplyTo)' $true 'skip' }

Write-Host ''
Write-Host ('Итого: ' + $script:Results.Count + ' проверок')
$fails = 0
foreach ($res in $script:Results) {
    $mark = if ($res.Pass) { 'PASS' } else { 'FAIL' }
    if ($res.Kind -eq 'check') {
        if ($res.Pass) { Write-Host ('  [PASS] ' + $res.Id + ' ' + $res.Name) -ForegroundColor Green }
        else { $fails++; Write-Host ('  [FAIL] ' + $res.Id + ' ' + $res.Name) -ForegroundColor Red; Write-Host ('          ' + $res.Detail) -ForegroundColor DarkGray }
    }
}
Write-Host ''
if ($fails -gt 0) {
    Write-Host ("Расхождений с контрактом: $fails — приёмка не зелёная (rc=1).") -ForegroundColor Red
    exit 1
}
Write-Host 'Все проверки по контракту зелёные (rc=0).' -ForegroundColor Green
exit 0