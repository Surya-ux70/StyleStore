/** Line icons for the store (24 px grid, 1.8 px stroke). Decorative: the button or link around them carries the label. */

type IconProps = { className?: string; filled?: boolean };

function Svg({ className = "h-6 w-6", children }: { className?: string; children: React.ReactNode }) {
  return (
    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" className={className} aria-hidden="true">
      {children}
    </svg>
  );
}

export const MenuIcon = ({ className }: IconProps) => (
  <Svg className={className}>
    <path d="M3 6h18M3 12h18M3 18h18" />
  </Svg>
);

export const SearchIcon = ({ className }: IconProps) => (
  <Svg className={className}>
    <circle cx="11" cy="11" r="7" />
    <path d="M20 20l-3.5-3.5" />
  </Svg>
);

export const HeartIcon = ({ className, filled }: IconProps) => (
  <Svg className={className}>
    <path d="M12 20s-7-4.4-7-10a4 4 0 017-2.6A4 4 0 0119 10c0 5.6-7 10-7 10z" fill={filled ? "currentColor" : "none"} />
  </Svg>
);

export const BagIcon = ({ className }: IconProps) => (
  <Svg className={className}>
    <path d="M5 8h14l-1 12H6L5 8z" />
    <path d="M9 8V6a3 3 0 016 0v2" />
  </Svg>
);

export const HomeIcon = ({ className }: IconProps) => (
  <Svg className={className}>
    <path d="M4 11l8-7 8 7v9H4v-9z" />
    <path d="M10 20v-5h4v5" />
  </Svg>
);

export const SparkIcon = ({ className }: IconProps) => (
  <Svg className={className}>
    <path d="M12 3v4M12 17v4M3 12h4M17 12h4M6 6l2.5 2.5M15.5 15.5L18 18M18 6l-2.5 2.5M8.5 15.5L6 18" />
  </Svg>
);

export const UserIcon = ({ className }: IconProps) => (
  <Svg className={className}>
    <circle cx="12" cy="8" r="4" />
    <path d="M4 21a8 8 0 0116 0" />
  </Svg>
);

export const ChevronIcon = ({ className = "h-4 w-4" }: IconProps) => (
  <Svg className={className}>
    <path d="M9 6l6 6-6 6" />
  </Svg>
);

export const BackIcon = ({ className = "h-5 w-5" }: IconProps) => (
  <Svg className={className}>
    <path d="M15 6l-6 6 6 6" />
  </Svg>
);

export const TruckIcon = ({ className }: IconProps) => (
  <Svg className={className}>
    <path d="M3 6h11v10H3zM14 10h4l3 3v3h-7" />
    <circle cx="7" cy="18" r="1.6" />
    <circle cx="17" cy="18" r="1.6" />
  </Svg>
);

export const ReturnIcon = ({ className }: IconProps) => (
  <Svg className={className}>
    <path d="M4 12a8 8 0 1 0 2.3-5.6L4 9" />
    <path d="M4 4v5h5" />
  </Svg>
);

export const CashIcon = ({ className }: IconProps) => (
  <Svg className={className}>
    <rect x="3" y="6" width="18" height="12" />
    <circle cx="12" cy="12" r="2.5" />
  </Svg>
);
