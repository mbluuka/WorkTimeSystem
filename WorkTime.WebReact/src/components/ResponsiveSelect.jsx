import React from 'react'

export default function ResponsiveSelect({ children, value, ...props }) {
  const options = React.Children.toArray(children).filter(option => React.isValidElement(option))
  const selected = options.find(option => String(option.props.value) === String(value)) || options[0]

  return (
    <span className="responsive-select">
      <select {...props} value={value}>{children}</select>
      <span className="responsive-select-caption" aria-hidden="true">
        <span>{selected?.props.children}</span>
      </span>
    </span>
  )
}
