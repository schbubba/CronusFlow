# Third-party notices

CronusFlow's proprietary [LICENSE](../LICENSE) applies to CronusFlow code and
content. Third-party components remain under their own licences and terms. This
file records required notices for native components that are embedded in a
package rather than listed as a separate lock-file dependency. It is
engineering documentation, not legal advice or a legal opinion. See the
[provenance register](provenance.md) and
[supply-chain evidence](supply-chain/README.md).

Entity Framework Core 8.0.34 packages (`Microsoft.EntityFrameworkCore`,
`.Relational`, `.Sqlite`, `.Sqlite.Core`, `.Abstractions` and `.Analyzers`) are
MIT licensed. `SQLitePCLRaw.bundle_e_sqlite3` 2.1.14 and its locked
`SQLitePCLRaw` packages are Apache-2.0 licensed and bundle native SQLite. The
locked versions, hashes and licence metadata are in the generated SBOM and
licence inventory described in [supply-chain evidence](supply-chain/README.md).
Module EF Core persistence projects (`CronusFlow.Databases.Data`,
`CronusFlow.Webhooks.Data`, `CronusFlow.Operations.Data`,
`CronusFlow.Calendar.Data`, `CronusFlow.Email.Data` and
`CronusFlow.Reporting.Data`) use the same locked packages and notices. The
optional `Npgsql.EntityFrameworkCore.PostgreSQL` 8.0.11 provider and its locked
Npgsql packages are PostgreSQL-licence components recorded in the generated SBOM
and licence inventory; see the PostgreSQL licence below.

## PgSqlParser 2.1.0

The optional PostgreSQL adapter uses PgSqlParser 2.1.0, published under the MIT
licence. Copyright (c) 2026 Babu Annamalai.

```text
The MIT License (MIT)

Copyright (c) 2026 Babu Annamalai

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

Source: <https://github.com/mysticmind/pgsqlparser-dotnet>.

## libpg_query 18.1.0 native libraries

PgSqlParser 2.1.0 bundles native `libpg_query` binaries for Linux (glibc and
musl), macOS and Windows on x64 and ARM64. `libpg_query` is not a separate
NuGet package: the supply-chain generator reads the PgSqlParser package
metadata (MIT), and the embedded native libraries are documented here and in
[NOTICE](../NOTICE). PgSqlParser's package notes identify the bundled parser as
libpg_query 18.1.0, built from the PostgreSQL 18.6 parser.

`libpg_query` component notices, per its upstream licence
(<https://github.com/pganalyze/libpg_query/blob/18-latest/LICENSE> and
<https://github.com/pganalyze/libpg_query/blob/18-latest/README.md>):

- **libpg_query wrapper and other parts:** BSD-3-Clause. Copyright (c) 2015,
  Lukas Fittl <lukas@fittl.com>; Copyright (c) 2016-2023, Duboce Labs, Inc.
  (pganalyze) <team@pganalyze.com>.
- **PostgreSQL server source used by libpg_query:** PostgreSQL licence. Portions
  Copyright (c) 1996-2026, The PostgreSQL Global Development Group. Portions
  Copyright (c) 1994, The Regents of the University of California.
- **upb Protobuf runtime (`vendor/upb`):** BSD-3-Clause. Copyright 2008 Google
  Inc.
- **utf8_range (`vendor/upb/third_party/utf8_range`):** MIT. Copyright (c) 2019
  Yibo Cai; Copyright 2022 Google LLC.
- **xxHash (`vendor/xxhash`):** BSD-2-Clause. Copyright (C) 2012-2020 Yann
  Collet.

### BSD-3-Clause (libpg_query)

```text
Copyright (c) 2015, Lukas Fittl <lukas@fittl.com>
Copyright (c) 2016-2023, Duboce Labs, Inc. (pganalyze) <team@pganalyze.com>
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this
list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice,
this list of conditions and the following disclaimer in the documentation
and/or other materials provided with the distribution.

* Neither the name of pg_query nor the names of its contributors may be used
to endorse or promote products derived from this software without specific
prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE
LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
POSSIBILITY OF SUCH DAMAGE.
```

The upb component uses the same BSD-3-Clause terms with Copyright 2008 Google
Inc. and the trademark disclaimer referring to Google; its exact notice is in
<https://github.com/pganalyze/libpg_query/blob/18-latest/vendor/upb/LICENSE>.

### PostgreSQL licence

```text
PostgreSQL Database Management System
(formerly known as Postgres, then as Postgres95)

Portions Copyright (c) 1996-2026, The PostgreSQL Global Development Group
Portions Copyright (c) 1994, The Regents of the University of California

Permission to use, copy, modify, and distribute this software and its
documentation for any purpose, without fee, and without a written agreement is
hereby granted, provided that the above copyright notice and this paragraph
and the following two paragraphs appear in all copies.

IN NO EVENT SHALL THE UNIVERSITY OF CALIFORNIA BE LIABLE TO ANY PARTY FOR
DIRECT, INDIRECT, SPECIAL, INCIDENTAL, OR CONSEQUENTIAL DAMAGES, INCLUDING
LOST PROFITS, ARISING OUT OF THE USE OF THIS SOFTWARE AND ITS DOCUMENTATION,
EVEN IF THE UNIVERSITY OF CALIFORNIA HAS BEEN ADVISED OF THE POSSIBILITY OF
SUCH DAMAGE.

THE UNIVERSITY OF CALIFORNIA SPECIFICALLY DISCLAIMS ANY WARRANTIES, INCLUDING,
BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE. THE SOFTWARE PROVIDED HEREUNDER IS ON AN "AS IS" BASIS,
AND THE UNIVERSITY OF CALIFORNIA HAS NO OBLIGATIONS TO PROVIDE MAINTENANCE,
SUPPORT, UPDATES, ENHANCEMENTS, OR MODIFICATIONS.
```

### MIT (utf8_range)

Copyright (c) 2019 Yibo Cai; Copyright 2022 Google LLC. The MIT terms are the
same as the PgSqlParser MIT text above, with these copyright holders.

### BSD-2-Clause (xxHash)

```text
Copyright (C) 2012-2020 Yann Collet

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE
LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
POSSIBILITY OF SUCH DAMAGE.
```

## Microsoft.Data.SqlClient 7.1.2 and SNI runtime

The optional SQL Server adapter and the optional Organization SQL Server EF
provider use Microsoft.Data.SqlClient 7.1.2 (MIT). Its transitive Windows
native package `Microsoft.Data.SqlClient.SNI.runtime` 7.1.2
is Microsoft proprietary software under the Microsoft Software License Terms
shipped as `LICENSE.txt` in that package. It is not an open-source package.
The project owner approved a narrow exception for this exact package version on
2026-12-28, recorded in
[`docs/supply-chain/licence-exceptions.json`](supply-chain/licence-exceptions.json);
the exception is not a legal opinion or a licence clearance. Redistribution of
the SQL Server adapter must comply with the Microsoft terms in the package.
