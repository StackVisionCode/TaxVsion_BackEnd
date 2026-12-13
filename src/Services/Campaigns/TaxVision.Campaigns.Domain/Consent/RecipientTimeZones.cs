using BuildingBlocks.TimeZones;

namespace TaxVision.Campaigns.Domain.Consent;

/// <summary>
/// CA-03: zonas posibles del destinatario de un SMS. Primero el estado de su dirección; si falta, el código de área
/// de su teléfono (+1). Un estado con dos zonas devuelve las dos (se exige la franja en ambas). Vacío = no se sabe.
/// </summary>
public static class RecipientTimeZones
{
    private const string Eastern = "America/New_York";
    private const string Central = "America/Chicago";
    private const string Mountain = "America/Denver";
    private const string Arizona = "America/Phoenix";
    private const string Pacific = "America/Los_Angeles";
    private const string Alaska = "America/Anchorage";
    private const string Aleutian = "America/Adak";
    private const string Hawaii = "Pacific/Honolulu";

    private static readonly IReadOnlyDictionary<string, string[]> ZonesByState = new Dictionary<string, string[]>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["AL"] = [Central],
        ["AK"] = [Alaska, Aleutian],
        ["AZ"] = [Arizona, Mountain],
        ["AR"] = [Central],
        ["CA"] = [Pacific],
        ["CO"] = [Mountain],
        ["CT"] = [Eastern],
        ["DE"] = [Eastern],
        ["DC"] = [Eastern],
        ["FL"] = [Eastern, Central],
        ["GA"] = [Eastern],
        ["HI"] = [Hawaii],
        ["ID"] = [Mountain, Pacific],
        ["IL"] = [Central],
        ["IN"] = [Eastern, Central],
        ["IA"] = [Central],
        ["KS"] = [Central, Mountain],
        ["KY"] = [Eastern, Central],
        ["LA"] = [Central],
        ["ME"] = [Eastern],
        ["MD"] = [Eastern],
        ["MA"] = [Eastern],
        ["MI"] = [Eastern, Central],
        ["MN"] = [Central],
        ["MS"] = [Central],
        ["MO"] = [Central],
        ["MT"] = [Mountain],
        ["NE"] = [Central, Mountain],
        ["NV"] = [Pacific, Mountain],
        ["NH"] = [Eastern],
        ["NJ"] = [Eastern],
        ["NM"] = [Mountain],
        ["NY"] = [Eastern],
        ["NC"] = [Eastern],
        ["ND"] = [Central, Mountain],
        ["OH"] = [Eastern],
        ["OK"] = [Central],
        ["OR"] = [Pacific, Mountain],
        ["PA"] = [Eastern],
        ["RI"] = [Eastern],
        ["SC"] = [Eastern],
        ["SD"] = [Central, Mountain],
        ["TN"] = [Eastern, Central],
        ["TX"] = [Central, Mountain],
        ["UT"] = [Mountain],
        ["VT"] = [Eastern],
        ["VA"] = [Eastern],
        ["WA"] = [Pacific],
        ["WV"] = [Eastern],
        ["WI"] = [Central],
        ["WY"] = [Mountain],
        ["PR"] = ["America/Puerto_Rico"],
        ["VI"] = ["America/St_Thomas"],
        ["GU"] = ["Pacific/Guam"],
        ["MP"] = ["Pacific/Saipan"],
        ["AS"] = ["Pacific/Pago_Pago"],
    };

    private static readonly IReadOnlyDictionary<string, string> StateByName = new Dictionary<string, string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["Alabama"] = "AL",
        ["Alaska"] = "AK",
        ["Arizona"] = "AZ",
        ["Arkansas"] = "AR",
        ["California"] = "CA",
        ["Colorado"] = "CO",
        ["Connecticut"] = "CT",
        ["Delaware"] = "DE",
        ["District of Columbia"] = "DC",
        ["Florida"] = "FL",
        ["Georgia"] = "GA",
        ["Hawaii"] = "HI",
        ["Idaho"] = "ID",
        ["Illinois"] = "IL",
        ["Indiana"] = "IN",
        ["Iowa"] = "IA",
        ["Kansas"] = "KS",
        ["Kentucky"] = "KY",
        ["Louisiana"] = "LA",
        ["Maine"] = "ME",
        ["Maryland"] = "MD",
        ["Massachusetts"] = "MA",
        ["Michigan"] = "MI",
        ["Minnesota"] = "MN",
        ["Mississippi"] = "MS",
        ["Missouri"] = "MO",
        ["Montana"] = "MT",
        ["Nebraska"] = "NE",
        ["Nevada"] = "NV",
        ["New Hampshire"] = "NH",
        ["New Jersey"] = "NJ",
        ["New Mexico"] = "NM",
        ["New York"] = "NY",
        ["North Carolina"] = "NC",
        ["North Dakota"] = "ND",
        ["Ohio"] = "OH",
        ["Oklahoma"] = "OK",
        ["Oregon"] = "OR",
        ["Pennsylvania"] = "PA",
        ["Rhode Island"] = "RI",
        ["South Carolina"] = "SC",
        ["South Dakota"] = "SD",
        ["Tennessee"] = "TN",
        ["Texas"] = "TX",
        ["Utah"] = "UT",
        ["Vermont"] = "VT",
        ["Virginia"] = "VA",
        ["Washington"] = "WA",
        ["West Virginia"] = "WV",
        ["Wisconsin"] = "WI",
        ["Wyoming"] = "WY",
        ["Puerto Rico"] = "PR",
        ["U.S. Virgin Islands"] = "VI",
        ["Virgin Islands"] = "VI",
        ["Guam"] = "GU",
        ["Northern Mariana Islands"] = "MP",
        ["American Samoa"] = "AS",
    };

    // Códigos de área de EE. UU. por estado (NANP). Los de Canadá y el Caribe no están: van a la franja de respaldo.
    private static readonly IReadOnlyDictionary<string, string> StateByAreaCode = BuildAreaCodes(
        ("AL", "205 251 256 334 483 659 938"),
        ("AK", "907"),
        ("AZ", "480 520 602 623 928"),
        ("AR", "327 479 501 870"),
        (
            "CA",
            "209 213 279 310 323 341 350 357 369 408 415 424 442 510 530 559 562 619 626 628 650 657 661 669 707 714 "
                + "747 760 805 818 820 831 840 858 909 916 925 949 951"
        ),
        ("CO", "303 719 720 970 983"),
        ("CT", "203 475 860 959"),
        ("DE", "302"),
        ("DC", "202 771"),
        ("FL", "239 305 321 324 352 386 407 448 561 645 656 689 727 728 754 772 786 813 850 863 904 941 954"),
        ("GA", "229 404 470 478 678 706 762 770 912 943"),
        ("HI", "808"),
        ("ID", "208 986"),
        ("IL", "217 224 309 312 331 447 464 618 630 708 730 773 779 815 847 861 872"),
        ("IN", "219 260 317 463 574 765 812 930"),
        ("IA", "319 515 563 641 712"),
        ("KS", "316 620 785 913"),
        ("KY", "270 364 502 606 859"),
        ("LA", "225 318 337 504 985"),
        ("ME", "207"),
        ("MD", "227 240 301 410 443 667"),
        ("MA", "339 351 413 508 617 774 781 857 978"),
        ("MI", "231 248 269 313 517 586 616 679 734 810 906 947 989"),
        ("MN", "218 320 507 612 651 763 924 952"),
        ("MS", "228 601 662 769"),
        ("MO", "235 314 417 557 573 636 660 816 975"),
        ("MT", "406"),
        ("NE", "308 402 531"),
        ("NV", "702 725 775"),
        ("NH", "603"),
        ("NJ", "201 551 609 640 732 848 856 862 908 973"),
        ("NM", "505 575"),
        ("NY", "212 315 329 332 347 363 516 518 585 607 624 631 646 680 716 718 838 845 914 917 929 934"),
        ("NC", "252 336 472 704 743 828 910 919 980 984"),
        ("ND", "701"),
        ("OH", "216 220 234 283 326 330 380 419 436 440 513 567 614 740 937"),
        ("OK", "405 539 572 580 918"),
        ("OR", "458 503 541 971"),
        ("PA", "215 223 267 272 412 445 484 570 582 610 717 724 814 835 878"),
        ("RI", "401"),
        ("SC", "803 821 839 843 854 864"),
        ("SD", "605"),
        ("TN", "423 615 629 731 865 901 931"),
        (
            "TX",
            "210 214 254 281 325 346 361 409 430 432 469 512 682 713 726 737 806 817 830 832 903 915 936 940 945 956 "
                + "972 979"
        ),
        ("UT", "385 435 801"),
        ("VT", "802"),
        ("VA", "276 434 540 571 686 703 757 804 826 948"),
        ("WA", "206 253 360 425 509 564"),
        ("WV", "304 681"),
        ("WI", "262 274 353 414 534 608 715 920"),
        ("WY", "307"),
        ("PR", "787 939"),
        ("VI", "340"),
        ("GU", "671"),
        ("MP", "670"),
        ("AS", "684")
    );

    /// <summary>Zonas posibles por la dirección (estado) o, si no hay, por el código de área del teléfono.</summary>
    public static IReadOnlyList<ResolvedTimeZone> For(string? region, string? phoneE164)
    {
        var state = StateOf(region) ?? StateOfPhone(phoneE164);
        if (state is null || !ZonesByState.TryGetValue(state, out var ids))
            return [];
        return [.. ids.Select(ResolvedTimeZone.Resolve).Where(zone => !zone.IsFallback)];
    }

    /// <summary>Código de dos letras del estado, aceptando el nombre completo. Null si no es un estado conocido.</summary>
    public static string? StateOf(string? region)
    {
        if (string.IsNullOrWhiteSpace(region))
            return null;
        var trimmed = region.Trim().TrimEnd('.');
        if (ZonesByState.ContainsKey(trimmed))
            return trimmed.ToUpperInvariant();
        return StateByName.GetValueOrDefault(trimmed);
    }

    private static string? StateOfPhone(string? phoneE164)
    {
        // +1 y diez dígitos: los tres primeros son el código de área.
        if (phoneE164 is not { Length: 12 } || !phoneE164.StartsWith("+1", StringComparison.Ordinal))
            return null;
        return StateByAreaCode.GetValueOrDefault(phoneE164.Substring(2, 3));
    }

    private static Dictionary<string, string> BuildAreaCodes(params (string State, string Codes)[] states)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (state, codes) in states)
        foreach (var code in codes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            map[code] = state;
        return map;
    }
}
