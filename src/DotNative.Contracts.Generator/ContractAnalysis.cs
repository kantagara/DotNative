using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace DotNative.Contracts
{
    /// <summary>Outcome of analysing every contract and error declaration of one compilation.</summary>
    public sealed class AnalysisResult
    {
        public AnalysisResult(
            ContractSet set,
            IReadOnlyList<ErrorModel> errors,
            IReadOnlyList<DiagnosticInfo> diagnostics
        )
        {
            Set = set;
            Errors = errors;
            Diagnostics = diagnostics;
        }

        /// <summary>The valid contracts.</summary>
        public ContractSet Set { get; }

        /// <summary>Every valid [NativeError] class in the compilation, referenced or not, by code.</summary>
        public IReadOnlyList<ErrorModel> Errors { get; }

        /// <summary>Parse and cross-contract diagnostics, de-duplicated, in a stable order.</summary>
        public IReadOnlyList<DiagnosticInfo> Diagnostics { get; }

        public bool HasErrors => Diagnostics.Count > 0;
    }

    public static class ContractAnalysis
    {
        public static AnalysisResult Analyze(Compilation compilation)
        {
            var (contracts, errors) = ContractParser.ParseAll(compilation);
            return Analyze(contracts, errors);
        }

        public static AnalysisResult Analyze(
            IEnumerable<ContractParse> contractParses,
            IEnumerable<ErrorParse> errorParses
        )
        {
            var diagnostics = new List<DiagnosticInfo>();
            var valid = new List<ContractModel>();
            foreach (var parse in contractParses)
            {
                diagnostics.AddRange(parse.Diagnostics);
                if (parse.Model is not null)
                    valid.Add(parse.Model);
            }

            var errors = new List<(ErrorModel Model, SourceLocationInfo? Location)>();
            foreach (var parse in errorParses)
            {
                diagnostics.AddRange(parse.Diagnostics);
                if (parse.Model is not null)
                    errors.Add((parse.Model, parse.Location));
            }

            // Duplicate error codes.
            var codes = new Dictionary<string, ErrorModel>(StringComparer.Ordinal);
            var uniqueErrors = new List<ErrorModel>();
            foreach (
                var (model, location) in errors
                    .OrderBy(e => e.Model.Code, StringComparer.Ordinal)
                    .ThenBy(e => e.Model.Clr, StringComparer.Ordinal)
            )
            {
                if (codes.TryGetValue(model.Code, out var first))
                {
                    diagnostics.Add(
                        new DiagnosticInfo(
                            "DNCH011",
                            "Error code '"
                                + model.Code
                                + "' is declared by both "
                                + first.Name
                                + " and "
                                + model.Name
                                + ".",
                            location
                        )
                    );
                    continue;
                }
                codes.Add(model.Code, model);
                uniqueErrors.Add(model);
            }

            // Duplicate channel IDs (name and version) and conflicting DTO names across contracts.
            var accepted = new List<ContractModel>();
            var seen = new Dictionary<string, ContractModel>(StringComparer.Ordinal);
            var dtoOwners = new Dictionary<string, DtoModel>(StringComparer.Ordinal);
            foreach (
                var contract in valid
                    .OrderBy(c => c.Name, StringComparer.Ordinal)
                    .ThenBy(c => c.Version)
                    .ThenBy(c => c.Clr, StringComparer.Ordinal)
            )
            {
                var key =
                    contract.Name + "/v" + contract.Version.ToString(CultureInfo.InvariantCulture);
                if (seen.TryGetValue(key, out var first))
                {
                    diagnostics.Add(
                        new DiagnosticInfo(
                            "DNCH015",
                            "Contract '"
                                + contract.Name
                                + "' version "
                                + contract.Version.ToString(CultureInfo.InvariantCulture)
                                + " is declared by both "
                                + first.InterfaceName
                                + " and "
                                + contract.InterfaceName
                                + ".",
                            contract.Location
                        )
                    );
                    continue;
                }
                seen.Add(key, contract);
                var conflict = false;
                foreach (var dto in contract.Dtos)
                {
                    if (dtoOwners.TryGetValue(dto.Name, out var existing) && !existing.Equals(dto))
                    {
                        diagnostics.Add(
                            new DiagnosticInfo(
                                "DNCH001",
                                "Contract '"
                                    + contract.Name
                                    + "' uses the type '"
                                    + dto.Name
                                    + "' ("
                                    + dto.Clr
                                    + "), which differs from the same-named type used by another contract ("
                                    + existing.Clr
                                    + "). Type names must be unique on the wire.",
                                contract.Location
                            )
                        );
                        conflict = true;
                    }
                }
                if (conflict)
                    continue;
                foreach (var dto in contract.Dtos)
                    dtoOwners[dto.Name] = dto;
                accepted.Add(contract);
            }

            ReportValueCycles(accepted, diagnostics);

            var distinct = new List<DiagnosticInfo>();
            var keys = new HashSet<DiagnosticInfo>();
            foreach (var diagnostic in diagnostics)
                if (keys.Add(diagnostic))
                    distinct.Add(diagnostic);
            return new AnalysisResult(ContractSet.Create(accepted), uniqueErrors, distinct);
        }

        /// <summary>
        /// A record that contains itself by value, directly or through other records, cannot be a Swift
        /// or C++ struct. Only a nullable or a plain member keeps the value inline; a list or a
        /// dictionary stores its elements out of line and breaks the cycle.
        /// </summary>
        private static void ReportValueCycles(
            List<ContractModel> contracts,
            List<DiagnosticInfo> diagnostics
        )
        {
            var records = new Dictionary<string, DtoModel>(StringComparer.Ordinal);
            var owners = new Dictionary<string, ContractModel>(StringComparer.Ordinal);
            foreach (var contract in contracts)
            foreach (var dto in contract.Dtos)
                if (dto.Kind == DtoKind.Record && !records.ContainsKey(dto.Name))
                {
                    records.Add(dto.Name, dto);
                    owners.Add(dto.Name, contract);
                }

            List<string> Inline(DtoModel record)
            {
                var targets = new List<string>();
                void Collect(TypeRef type)
                {
                    switch (type.Kind)
                    {
                        case TypeKind.Record:
                            if (type.Name is { } name && !targets.Contains(name))
                                targets.Add(name);
                            break;
                        case TypeKind.Nullable:
                            Collect(type.Element!);
                            break;
                    }
                }
                foreach (var member in record.Members)
                    Collect(member.Type);
                targets.Sort(StringComparer.Ordinal);
                return targets;
            }

            var edges = records.ToDictionary(
                r => r.Key,
                r => Inline(r.Value),
                StringComparer.Ordinal
            );
            var state = new Dictionary<string, int>(StringComparer.Ordinal);
            var path = new List<string>();
            var reported = new HashSet<string>(StringComparer.Ordinal);

            void Visit(string name)
            {
                state[name] = 1;
                path.Add(name);
                foreach (var target in edges[name])
                {
                    if (!records.ContainsKey(target))
                        continue;
                    if (state.TryGetValue(target, out var seen))
                    {
                        if (seen != 1)
                            continue;
                        var cycle = path.Skip(path.IndexOf(target)).ToList();
                        var start = cycle.IndexOf(
                            cycle.OrderBy(n => n, StringComparer.Ordinal).First()
                        );
                        cycle = cycle.Skip(start).Concat(cycle.Take(start)).ToList();
                        if (!reported.Add(string.Join(">", cycle)))
                            continue;
                        diagnostics.Add(
                            new DiagnosticInfo(
                                "DNCH016",
                                "Record '"
                                    + cycle[0]
                                    + "' contains itself by value ("
                                    + string.Join(" -> ", cycle.Append(cycle[0]))
                                    + "). Swift and C++ cannot declare such a struct; break the cycle with a list or dictionary member.",
                                owners[cycle[0]].Location
                            )
                        );
                        continue;
                    }
                    Visit(target);
                }
                path.RemoveAt(path.Count - 1);
                state[name] = 2;
            }

            foreach (var name in records.Keys.OrderBy(n => n, StringComparer.Ordinal))
                if (!state.ContainsKey(name))
                    Visit(name);
        }
    }
}
