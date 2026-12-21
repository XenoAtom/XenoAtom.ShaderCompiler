// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

// Most of the time is spent in the `dotnet build` of the test projects, which are independent of each other
[assembly: Parallelize(Workers = 4, Scope = ExecutionScope.MethodLevel)]
